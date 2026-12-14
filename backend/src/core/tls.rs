use std::fs::File;
use std::io::BufReader;
use std::net::SocketAddr;
use std::sync::Arc;
use std::time::Duration;

use anyhow::{Context, Result, anyhow};
use axum::Router;
use hyper_util::rt::{TokioExecutor, TokioIo};
use hyper_util::server::conn::auto::Builder as AutoBuilder;
use hyper_util::service::TowerToHyperService;
use rustls::RootCertStore;
use rustls::ServerConfig;
use rustls::pki_types::{CertificateDer, PrivateKeyDer};
use rustls::server::WebPkiClientVerifier;
use tokio::net::TcpListener;
use tokio_rustls::TlsAcceptor;

use crate::core::config::Settings;

/// Serves the Axum router over HTTP or native HTTPS (TLS 1.2+ / HTTP/1.1 + HTTP/2).
///
/// When `TLS_CLIENT_CA_FILE` is set (Cloudflare Authenticated Origin Pulls):
/// - External connections MUST present a valid client certificate signed by that CA (mTLS).
/// - Loopback connections (`127.0.0.1` / `::1`) bypass client-cert verification so Docker's
///   `HEALTHCHECK` (`curl -fsk https://localhost:8080/health/live`) works without a client cert.
pub async fn serve(
    router: Router,
    settings: &Settings,
    mut shutdown: tokio::sync::watch::Receiver<bool>,
) -> Result<()> {
    let addr = SocketAddr::from(([0, 0, 0, 0], settings.port));
    let listener = TcpListener::bind(addr)
        .await
        .with_context(|| format!("bind TCP {addr}"))?;

    if settings.tls_cert_file.is_empty() {
        tracing::info!(%addr, tls = false, mtls = false, "listening");
        axum::serve(listener, router)
            .with_graceful_shutdown(async move {
                let _ = shutdown.changed().await;
            })
            .await
            .context("axum HTTP server error")?;
        return Ok(());
    }

    let _ = rustls::crypto::aws_lc_rs::default_provider().install_default();
    let provider = Arc::new(rustls::crypto::aws_lc_rs::default_provider());

    let (open_acceptor, mtls_acceptor) = build_tls_acceptors(
        provider,
        &settings.tls_cert_file,
        &settings.tls_key_file,
        &settings.tls_client_ca_file,
    )?;

    tracing::info!(
        %addr,
        tls = true,
        mtls = mtls_acceptor.is_some(),
        "listening (HTTPS)"
    );

    loop {
        tokio::select! {
            accepted = listener.accept() => {
                let (tcp_stream, peer) = match accepted {
                    Ok(pair) => pair,
                    Err(err) => {
                        tracing::warn!(error = %err, "TCP accept failed");
                        continue;
                    }
                };
                let _ = tcp_stream.set_nodelay(true);
                let acceptor = match (&mtls_acceptor, peer.ip().is_loopback()) {
                    (Some(mtls), false) => mtls.clone(),
                    _ => open_acceptor.clone(),
                };
                let svc = router.clone();
                tokio::spawn(async move {
                    let tls_stream = match tokio::time::timeout(Duration::from_secs(15), acceptor.accept(tcp_stream)).await {
                        Ok(Ok(stream)) => stream,
                        Ok(Err(err)) => {
                            tracing::debug!(%peer, error = %err, "TLS/mTLS handshake rejected");
                            return;
                        }
                        Err(_) => {
                            tracing::debug!(%peer, "TLS handshake timed out");
                            return;
                        }
                    };
                    let io = TokioIo::new(tls_stream);
                    let hyper_service = TowerToHyperService::new(svc);
                    if let Err(err) = AutoBuilder::new(TokioExecutor::new())
                        .serve_connection(io, hyper_service)
                        .await
                    {
                        tracing::debug!(%peer, error = %err, "HTTP connection error");
                    }
                });
            }
            _ = shutdown.changed() => {
                tracing::info!("shutdown signal received, stopping TLS listener");
                break;
            }
        }
    }
    Ok(())
}

fn load_certs(path: &str) -> Result<Vec<CertificateDer<'static>>> {
    let file = File::open(path).with_context(|| format!("open TLS cert {path}"))?;
    let mut reader = BufReader::new(file);
    let certs: Vec<_> = rustls_pemfile::certs(&mut reader)
        .collect::<std::result::Result<_, _>>()
        .with_context(|| format!("parse PEM certificates from {path}"))?;
    if certs.is_empty() {
        return Err(anyhow!("no PEM certificates found in {path}"));
    }
    Ok(certs)
}

fn load_key(path: &str) -> Result<PrivateKeyDer<'static>> {
    let file = File::open(path).with_context(|| format!("open TLS key {path}"))?;
    let mut reader = BufReader::new(file);
    rustls_pemfile::private_key(&mut reader)
        .with_context(|| format!("parse PEM private key from {path}"))?
        .ok_or_else(|| anyhow!("no private key found in {path}"))
}

fn build_tls_acceptors(
    provider: Arc<rustls::crypto::CryptoProvider>,
    cert_path: &str,
    key_path: &str,
    client_ca_path: &str,
) -> Result<(TlsAcceptor, Option<TlsAcceptor>)> {
    let certs = load_certs(cert_path)?;
    let key = load_key(key_path)?;

    let mut open_cfg = ServerConfig::builder_with_provider(provider.clone())
        .with_safe_default_protocol_versions()
        .context("select TLS protocol versions")?
        .with_no_client_auth()
        .with_single_cert(certs.clone(), key.clone_key())
        .context("build TLS ServerConfig")?;
    open_cfg.alpn_protocols = vec![b"h2".to_vec(), b"http/1.1".to_vec()];
    let open = TlsAcceptor::from(Arc::new(open_cfg));

    if client_ca_path.is_empty() {
        return Ok((open, None));
    }

    let ca_certs = load_certs(client_ca_path)?;
    let mut roots = RootCertStore::empty();
    for cert in ca_certs {
        roots.add(cert).context("add client CA certificate")?;
    }
    let verifier = WebPkiClientVerifier::builder_with_provider(Arc::new(roots), provider.clone())
        .build()
        .context("build Cloudflare Authenticated Origin Pull mTLS verifier")?;

    let mut mtls_cfg = ServerConfig::builder_with_provider(provider)
        .with_safe_default_protocol_versions()
        .context("select mTLS protocol versions")?
        .with_client_cert_verifier(verifier)
        .with_single_cert(certs, key)
        .context("build mTLS ServerConfig")?;
    mtls_cfg.alpn_protocols = vec![b"h2".to_vec(), b"http/1.1".to_vec()];
    Ok((open, Some(TlsAcceptor::from(Arc::new(mtls_cfg)))))
}
