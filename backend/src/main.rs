use std::sync::{
    Arc,
    atomic::{AtomicBool, Ordering},
};
use std::time::Duration;

use anyhow::{Context, Result, bail};
use base64::{Engine as _, engine::general_purpose::URL_SAFE_NO_PAD};
use rand::RngCore;
use sqlx::postgres::PgPoolOptions;
use tokio::sync::{Semaphore, watch};
use tracing_subscriber::{EnvFilter, fmt, layer::SubscriberExt, util::SubscriberInitExt};

use decisao_backend::{
    AppState, build_router, catalog,
    core::{
        auth::{AccessCache, listen_access_invalidations},
        config::Settings,
        crypto::{Passwords, Sealer, password_policy_errors},
        ids::now_utc,
        jwt::JwtService,
        mail::Mailer,
        retention::{expire_quotes_job, run_cleanup_job, run_retention_job},
        storage::{Images, Storage},
        tls,
    },
    routes::{
        billing::service::run_billing_job,
        health::HealthCache,
        platform::session::{create_platform_account, normalize_email},
        syncer::{
            hub::{ChangeHub, listen_changes},
            push::run_push_worker,
        },
        utils::Lookups,
    },
};

fn main() -> Result<()> {
    let _ = dotenvy::dotenv();

    let workers = detect_worker_threads();
    let rt = tokio::runtime::Builder::new_multi_thread()
        .worker_threads(workers)
        .enable_all()
        .build()
        .context("build Tokio runtime")?;
    rt.block_on(async_main(workers))
}

/// Detects the effective CPU quota for this container (Linux cgroups v2 / v1) or `TOKIO_WORKER_THREADS`,
/// preventing Tokio from spawning excess threads & glibc arenas when CPU-capped (e.g. `--cpus=1`).
fn detect_worker_threads() -> usize {
    if let Ok(raw) = std::env::var("TOKIO_WORKER_THREADS")
        && let Ok(n) = raw.trim().parse::<usize>()
        && n >= 1
    {
        return n;
    }
    let host_cpus = std::thread::available_parallelism()
        .map(|n| n.get())
        .unwrap_or(1);

    // cgroups v2: "/sys/fs/cgroup/cpu.max" contains "<quota> <period>" or "max <period>"
    if let Ok(text) = std::fs::read_to_string("/sys/fs/cgroup/cpu.max") {
        let mut parts = text.split_whitespace();
        if let (Some(quota_s), Some(period_s)) = (parts.next(), parts.next())
            && quota_s != "max"
            && let (Ok(quota), Ok(period)) = (quota_s.parse::<u64>(), period_s.parse::<u64>())
            && period > 0
            && quota > 0
        {
            let cpus = quota.div_ceil(period) as usize;
            return cpus.clamp(1, host_cpus);
        }
    }

    // cgroups v1 fallback
    if let (Ok(q_s), Ok(p_s)) = (
        std::fs::read_to_string("/sys/fs/cgroup/cpu/cpu.cfs_quota_us"),
        std::fs::read_to_string("/sys/fs/cgroup/cpu/cpu.cfs_period_us"),
    ) && let (Ok(quota), Ok(period)) = (q_s.trim().parse::<i64>(), p_s.trim().parse::<i64>())
        && quota > 0
        && period > 0
    {
        let cpus = (quota as u64).div_ceil(period as u64) as usize;
        return cpus.clamp(1, host_cpus);
    }

    host_cpus
}

async fn async_main(worker_threads: usize) -> Result<()> {

    let args: Vec<String> = std::env::args().collect();
    if let Some(cmd) = args.get(1).map(|s| s.as_str()) {
        match cmd {
            "platform-operator" => {
                return run_platform_operator(&args[2..]).await;
            }
            "--help" | "-h" | "help" => {
                print_usage();
                return Ok(());
            }
            other => {
                bail!("unknown subcommand '{other}'. Run with --help for usage.");
            }
        }
    }

    let env_filter = EnvFilter::try_from_default_env().unwrap_or_else(|_| {
        let level = std::env::var("LOG_LEVEL").unwrap_or_else(|_| "info".into());
        if level.eq_ignore_ascii_case("debug") {
            EnvFilter::new("debug,decisao_backend=debug,tower_http=debug")
        } else {
            EnvFilter::new(format!("{level},decisao_backend={level},tower_http=warn"))
        }
    });
    tracing_subscriber::registry()
        .with(env_filter)
        .with(fmt::layer().json().flatten_event(true))
        .init();

    let settings = Settings::from_env().context("load configuration")?;

    tracing::info!(
        port = settings.port,
        worker_threads = worker_threads,
        tls = !settings.tls_cert_file.is_empty(),
        mtls = !settings.tls_client_ca_file.is_empty(),
        storage = %settings.storage_backend,
        "starting Decisão ERP Rust API"
    );

    let db = PgPoolOptions::new()
        .max_connections(settings.database_max_connections)
        .acquire_timeout(settings.database_acquisition_timeout)
        .connect(&settings.database_url)
        .await
        .context("connect to PostgreSQL")?;

    if settings.migrate_at_start {
        tracing::info!("running SQLx database migrations");
        sqlx::migrate!("./migrations")
            .run(&db)
            .await
            .context("run SQLx migrations")?;
        catalog::sync_permissions(&db)
            .await
            .context("sync permissions catalog")?;
    }

    let storage = Arc::new(
        Storage::from_settings(&settings)
            .await
            .context("initialize object storage")?,
    );
    let jwt = JwtService::from_settings(&settings).context("initialize JWT keys")?;
    let sealer = Sealer::from_settings(&settings).context("initialize AES-256-GCM sealer")?;
    let passwords = Passwords::new(settings.password_hash_max_concurrent);
    let access_cache = Arc::new(AccessCache::new());
    let mailer = Mailer::from_settings(&settings);
    let lookups = Lookups::from_settings(&settings);
    let images = Images::new(storage, &settings);
    let change_hub = Arc::new(ChangeHub::new());
    let report_permits = Arc::new(Semaphore::new(settings.report_max_concurrent.max(1)));

    let state = Arc::new(AppState {
        settings: settings.clone(),
        db: db.clone(),
        jwt,
        passwords,
        sealer,
        access_cache: access_cache.clone(),
        images,
        mailer: mailer.clone(),
        lookups,
        health_cache: HealthCache::default(),
        change_hub: change_hub.clone(),
        report_permits,
        draining: AtomicBool::new(false),
    });

    let (shutdown_tx, shutdown_rx) = watch::channel(false);

    // Background listener for cross-replica access cache invalidations.
    let listen_task = tokio::spawn(listen_access_invalidations(
        settings.database_url.clone(),
        access_cache,
        shutdown_rx.clone(),
    ));

    // Background listener for PostgreSQL `decisao_changes` -> SSE & Expo Push.
    let changes_task = tokio::spawn(listen_changes(
        settings.database_url.clone(),
        change_hub.clone(),
        shutdown_rx.clone(),
    ));

    // Background Expo Push wakeup worker.
    let push_task = if settings.jobs_enabled {
        Some(tokio::spawn(run_push_worker(
            db.clone(),
            change_hub,
            settings.clone(),
            shutdown_rx.clone(),
        )))
    } else {
        None
    };

    // Background mail outbox flush loop (every 10s).
    let mail_task = if settings.jobs_enabled {
        let pool = db.clone();
        let mail = mailer;
        let mut rx = shutdown_rx.clone();
        Some(tokio::spawn(async move {
            let mut ticker = tokio::time::interval(Duration::from_secs(10));
            loop {
                tokio::select! {
                    _ = ticker.tick() => {
                        if let Err(err) = mail.flush_pending(&pool).await {
                            tracing::warn!(error = %err, "email outbox flush failed");
                        }
                    }
                    _ = rx.changed() => break,
                }
            }
        }))
    } else {
        None
    };

    // Background hourly jobs: cleanup, quote expiry, billing cycle, and optional tenant retention.
    let hourly_task = if settings.jobs_enabled {
        let job_state = state.clone();
        let mut rx = shutdown_rx.clone();
        Some(tokio::spawn(async move {
            let mut ticker = tokio::time::interval(Duration::from_secs(3600));
            loop {
                tokio::select! {
                    _ = ticker.tick() => {
                        if let Err(err) = run_cleanup_job(&job_state.db).await {
                            tracing::warn!(error = %err, "cleanup job failed");
                        }
                        if let Err(err) = expire_quotes_job(&job_state.db).await {
                            tracing::warn!(error = %err, "quote expiry job failed");
                        }
                        if let Err(err) = run_billing_job(&job_state).await {
                            tracing::warn!(error = %err, "billing job failed");
                        }
                        if job_state.settings.tenant_retention_enabled
                            && let Err(err) = run_retention_job(&job_state, now_utc()).await
                        {
                            tracing::warn!(error = %err, "company retention job failed");
                        }
                    }
                    _ = rx.changed() => break,
                }
            }
        }))
    } else {
        None
    };

    // Graceful shutdown handler (SIGINT / SIGTERM).
    let state_for_signal = state.clone();
    let delay = settings.shutdown_delay;
    tokio::spawn(async move {
        wait_for_shutdown_signal().await;
        tracing::info!(?delay, "shutdown signal received, marking readiness DOWN");
        state_for_signal.draining.store(true, Ordering::Release);
        if !delay.is_zero() {
            tokio::time::sleep(delay).await;
        }
        let _ = shutdown_tx.send(true);
    });

    let router = build_router(state);
    let serve_res = tls::serve(router, &settings, shutdown_rx).await;

    let _ = listen_task.await;
    let _ = changes_task.await;
    if let Some(t) = push_task {
        let _ = t.await;
    }
    if let Some(t) = mail_task {
        let _ = t.await;
    }
    if let Some(t) = hourly_task {
        let _ = t.await;
    }
    db.close().await;

    serve_res
}

fn print_usage() {
    println!("Decisão ERP Rust API");
    println!();
    println!("USAGE:");
    println!("  decisao                                                Start the HTTP/HTTPS API server");
    println!("  decisao platform-operator --email <email> --name <name> Create a platform operator account");
}

/// CLI subcommand `platform-operator --email <e-mail> --name <name>` (1:1 parity with Go CLI).
/// Uses `PLATFORM_OPERATOR_PASSWORD` env var or generates a random password printed once;
/// TOTP MFA is configured on first sign-in.
async fn run_platform_operator(args: &[String]) -> Result<()> {
    let mut email = String::new();
    let mut name = String::new();

    let mut i = 0;
    while i < args.len() {
        let arg = args[i].as_str();
        if let Some(val) = arg.strip_prefix("--email=") {
            email = val.to_string();
        } else if arg == "--email" || arg == "-email" {
            i += 1;
            email = args.get(i).cloned().unwrap_or_default();
        } else if let Some(val) = arg.strip_prefix("--name=") {
            name = val.to_string();
        } else if arg == "--name" || arg == "-name" {
            i += 1;
            name = args.get(i).cloned().unwrap_or_default();
        } else if arg == "--help" || arg == "-h" {
            println!("usage: decisao platform-operator --email <e-mail> --name <name>");
            return Ok(());
        } else {
            bail!("unexpected flag '{arg}'. usage: platform-operator --email <e-mail> --name <name>");
        }
        i += 1;
    }

    let email = email.trim();
    let name = name.trim();
    if email.is_empty() || name.is_empty() {
        bail!("usage: platform-operator --email <e-mail> --name <name>");
    }

    let (password, generated) = match std::env::var("PLATFORM_OPERATOR_PASSWORD") {
        Ok(pw) if !pw.is_empty() => (pw, false),
        _ => {
            let mut raw = [0u8; 18];
            rand::thread_rng().fill_bytes(&mut raw);
            (URL_SAFE_NO_PAD.encode(raw), true)
        }
    };

    let normalized = normalize_email(email);
    let problems = password_policy_errors(Some(&password), &normalized);
    if !problems.is_empty() {
        bail!("PLATFORM_OPERATOR_PASSWORD: {}", problems.join(" "));
    }

    let settings = Settings::from_env().context("load configuration")?;
    let db = PgPoolOptions::new()
        .max_connections(settings.database_max_connections.min(4))
        .acquire_timeout(settings.database_acquisition_timeout)
        .connect(&settings.database_url)
        .await
        .context("connect to PostgreSQL")?;

    if settings.migrate_at_start {
        sqlx::migrate!("./migrations")
            .run(&db)
            .await
            .context("run SQLx migrations")?;
        catalog::sync_permissions(&db)
            .await
            .context("sync permissions catalog")?;
    }

    let passwords = Passwords::new(1);
    let mut tx = db.begin().await.context("begin transaction")?;
    let id = create_platform_account(
        &mut tx,
        None,
        None,
        &passwords,
        &normalized,
        name,
        &password,
        "operator",
        None,
        now_utc(),
    )
    .await
    .map_err(|e| anyhow::anyhow!("{e}"))?;
    tx.commit().await.context("commit operator creation")?;
    db.close().await;

    println!("Operator {normalized} ({id}) created.");
    if generated {
        println!(
            "Password: {password}\n(shown once; the authenticator app is set up at the first signin)"
        );
    }
    Ok(())
}

async fn wait_for_shutdown_signal() {
    let ctrl_c = async {
        let _ = tokio::signal::ctrl_c().await;
    };

    #[cfg(unix)]
    let terminate = async {
        if let Ok(mut sig) =
            tokio::signal::unix::signal(tokio::signal::unix::SignalKind::terminate())
        {
            sig.recv().await;
        }
    };

    #[cfg(not(unix))]
    let terminate = std::future::pending::<()>();

    tokio::select! {
        _ = ctrl_c => {},
        _ = terminate => {},
    }
}
