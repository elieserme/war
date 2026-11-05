use std::net::SocketAddr;

use decisao::core::{jobs, settings::Settings};
use tracing_subscriber::EnvFilter;

#[tokio::main]
async fn main() -> Result<(), String> {
    tracing_subscriber::fmt()
        .with_env_filter(EnvFilter::try_from_default_env().unwrap_or_else(|_| "info".into()))
        // Colors only on a terminal: not in the logs of docker
        .with_ansi(std::io::IsTerminal::is_terminal(&std::io::stdout()))
        .init();
    // seed-demo [options]: makes a demonstration company through the API itself, on the
    // loopback, and exits (demo.rs)
    let args: Vec<String> = std::env::args().skip(1).collect();
    if args.first().map(String::as_str) == Some("seed-demo") {
        if let Err(e) = decisao::demo::command(&args[1..]).await {
            eprintln!("seed-demo: {e}");
            std::process::exit(1);
        }
        return Ok(());
    }
    let settings = Settings::from_env()?;
    let db = decisao::connect(&settings).await?;
    if settings.migrate_at_start {
        decisao::migrate(&db).await?;
    }
    let port = settings.port;
    let jobs_enabled = settings.jobs_enabled;
    let state = decisao::build_state(settings, db)?;
    if jobs_enabled {
        jobs::start(state.clone());
    }
    let listener = tokio::net::TcpListener::bind(("0.0.0.0", port))
        .await
        .map_err(|e| format!("Listen: {e}"))?;
    tracing::info!("Listening on :{port}");
    axum::serve(
        listener,
        decisao::app(state).into_make_service_with_connect_info::<SocketAddr>(),
    )
    .with_graceful_shutdown(stopped())
    .await
    .map_err(|e| format!("Serve: {e}"))
}

// Ctrl+C, or the SIGTERM of docker stop: the requests in flight finish first
async fn stopped() {
    #[cfg(unix)]
    {
        use tokio::signal::unix::{SignalKind, signal};
        let mut term = signal(SignalKind::terminate()).expect("the SIGTERM handler");
        tokio::select! {
            _ = tokio::signal::ctrl_c() => {}
            _ = term.recv() => {}
        }
    }
    #[cfg(not(unix))]
    tokio::signal::ctrl_c().await.ok();
    tracing::info!("Stopping");
}
