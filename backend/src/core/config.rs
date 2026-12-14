use std::env;
use std::time::Duration;

use anyhow::{Context, Result, bail};

/// Runtime settings loaded from environment variables (1:1 parity with the Go API,
/// omitting API_DOMAIN validation and in-API rate limiting because Cloudflare fronts the API).
#[derive(Debug, Clone)]
pub struct Settings {
    pub database_url: String,
    pub database_max_connections: u32,
    pub database_acquisition_timeout: Duration,
    pub migrate_at_start: bool,
    pub shutdown_delay: Duration,
    pub port: u16,

    // JWT (RS256)
    pub jwt_private_key_location: String,
    pub jwt_public_key_location: String,
    pub jwt_issuer: String,
    pub jwt_audience: String,
    pub access_token_ttl_seconds: i64,
    pub refresh_token_ttl_days: i64,
    pub invite_ttl_hours: i64,
    pub password_reset_ttl_minutes: i64,

    // Native HTTPS + Cloudflare Authenticated Origin Pulls (mTLS)
    pub tls_cert_file: String,
    pub tls_key_file: String,
    pub tls_client_ca_file: String,

    // CORS & URLs
    pub web_url: String,
    pub admin_url: String,
    pub website_url: String,
    pub cors_enabled: bool,

    // External lookups
    pub external_lookups_enabled: bool,
    pub brasil_api_url: String,
    pub via_cep_url: String,
    pub ibge_url: String,

    // Mail / SMTP
    pub mail_from: String,
    pub support_email: String,
    pub smtp_host: String,
    pub smtp_port: u16,
    pub smtp_username: String,
    pub smtp_password: String,
    pub smtp_tls: bool,
    pub mail_mock: bool,

    // Storage (RustFS / S3 or memory)
    pub storage_backend: String,
    pub s3_bucket: String,
    pub s3_public_base_url: String,
    pub s3_endpoint: String,
    pub s3_region: String,
    pub s3_access_key_id: String,
    pub s3_secret_access_key: String,
    pub s3_force_path_style: bool,
    pub s3_presign_ttl_seconds: u64,
    pub s3_auto_create_bucket: bool,

    // Concurrency & limits
    pub max_upload_bytes: usize,
    pub max_body_bytes: usize,
    pub image_max_concurrent: usize,
    pub password_hash_max_concurrent: usize,
    pub jobs_enabled: bool,
    pub report_max_rows: usize,
    pub report_timeout_seconds: u64,
    pub report_max_concurrent: usize,

    // Tenancy retention
    pub tenant_inactive_days: i64,
    pub tenant_retention_enabled: bool,

    // Sealing key (AES-256-GCM for TOTP, ACBr tokens, fiscal portal passwords)
    pub platform_totp_key: String,

    // Billing & Mercado Pago
    pub billing_trial_days: i64,
    pub billing_invoice_days_before: i64,
    pub billing_grace_days: i64,
    pub mercado_pago_access_token: String,
    pub mercado_pago_public_key: String,
    pub mercado_pago_webhook_secret: String,
    pub mercado_pago_api_url: String,
    pub mercado_pago_notification_url: String,

    // Mobile push (Expo)
    pub expo_push_access_token: String,
    pub expo_push_url: String,

    // Fiscal technical contact
    pub fiscal_tech_cnpj: String,
    pub fiscal_tech_contact: String,
    pub fiscal_tech_email: String,
    pub fiscal_tech_phone: String,
}

impl Settings {
    pub fn from_env() -> Result<Self> {
        Self::from_lookup(|k| env::var(k).ok())
    }

    pub fn from_lookup<F>(get: F) -> Result<Self>
    where
        F: Fn(&str) -> Option<String>,
    {
        let text = |name: &str, fallback: &str| -> String {
            get(name)
                .filter(|v| !v.is_empty())
                .unwrap_or_else(|| fallback.to_string())
        };
        let raw = |name: &str| -> String { get(name).unwrap_or_default() };
        let number = |name: &str, fallback: i64| -> Result<i64> {
            let s = text(name, &fallback.to_string());
            s.trim()
                .parse::<i64>()
                .with_context(|| format!("{name} must be a number"))
        };
        let flag = |name: &str, fallback: bool| -> Result<bool> {
            let s = text(name, if fallback { "true" } else { "false" });
            match s.trim().to_ascii_lowercase().as_str() {
                "true" => Ok(true),
                "false" => Ok(false),
                _ => bail!("{name} must be true or false"),
            }
        };

        let acquisition = parse_duration(&text("DATABASE_ACQUISITION_TIMEOUT", "5S"))
            .context("DATABASE_ACQUISITION_TIMEOUT must be a duration such as 5S")?;
        let shutdown_delay = parse_duration(&text("SHUTDOWN_DELAY", "0S"))
            .context("SHUTDOWN_DELAY must be a duration such as 5S")?;

        let tls_cert_file = raw("TLS_CERT_FILE").trim().to_string();
        let tls_key_file = raw("TLS_KEY_FILE").trim().to_string();
        let tls_client_ca_file = raw("TLS_CLIENT_CA_FILE").trim().to_string();

        if tls_cert_file.is_empty() != tls_key_file.is_empty() {
            bail!("TLS_CERT_FILE and TLS_KEY_FILE go together: set both for HTTPS, or neither");
        }
        if !tls_client_ca_file.is_empty() && tls_cert_file.is_empty() {
            bail!("TLS_CLIENT_CA_FILE needs TLS_CERT_FILE and TLS_KEY_FILE");
        }

        let tenant_inactive_days = number("TENANT_INACTIVE_DAYS", 90)?.max(1);
        if tenant_inactive_days < 15 {
            bail!("TENANT_INACTIVE_DAYS must be at least 15");
        }

        let raw_db_url = text("DATABASE_URL", "postgres://decisao:decisao@localhost:5432/decisao");
        let database_url = normalize_conn_string(&raw_db_url)?;

        Ok(Self {
            database_url,
            database_max_connections: number("DATABASE_MAX_CONNECTIONS", 20)?.max(1) as u32,
            database_acquisition_timeout: acquisition,
            migrate_at_start: flag("MIGRATE_AT_START", true)?,
            shutdown_delay,
            port: number("PORT", 8080)?.clamp(1, 65535) as u16,

            jwt_private_key_location: text("JWT_PRIVATE_KEY_LOCATION", "/run/secrets/jwt-private.pem"),
            jwt_public_key_location: text("JWT_PUBLIC_KEY_LOCATION", "/run/secrets/jwt-public.pem"),
            jwt_issuer: text("JWT_ISSUER", "https://decisao.net/issuer"),
            jwt_audience: text("JWT_AUDIENCE", "decisao-clients"),
            access_token_ttl_seconds: number("JWT_ACCESS_TTL_SECONDS", 900)?,
            refresh_token_ttl_days: number("REFRESH_TOKEN_TTL_DAYS", 30)?,
            invite_ttl_hours: number("INVITE_TTL_HOURS", 72)?,
            password_reset_ttl_minutes: number("PASSWORD_RESET_TTL_MINUTES", 30)?,

            tls_cert_file,
            tls_key_file,
            tls_client_ca_file,

            web_url: text("WEB_URL", "http://localhost:5174"),
            admin_url: text("ADMIN_URL", "http://localhost:5173"),
            website_url: text("WEBSITE_URL", "https://decisao.net"),
            cors_enabled: flag("CORS_ENABLED", false)?,

            external_lookups_enabled: flag("EXTERNAL_LOOKUPS_ENABLED", true)?,
            brasil_api_url: text("BRASILAPI_URL", "https://brasilapi.com.br/api"),
            via_cep_url: text("VIACEP_URL", "https://viacep.com.br"),
            ibge_url: text("IBGE_URL", "https://servicodados.ibge.gov.br"),

            mail_from: text("MAIL_FROM", "decisao.net <nao-responda@decisao.net>"),
            support_email: raw("SUPPORT_EMAIL").trim().to_string(),
            smtp_host: text("SMTP_HOST", "localhost"),
            smtp_port: number("SMTP_PORT", 1025)?.clamp(1, 65535) as u16,
            smtp_username: raw("SMTP_USERNAME"),
            smtp_password: raw("SMTP_PASSWORD"),
            smtp_tls: flag("SMTP_TLS", false)?,
            mail_mock: flag("MAIL_MOCK", false)?,

            storage_backend: text("STORAGE_BACKEND", "s3"),
            s3_bucket: text("S3_BUCKET", "erp-files"),
            s3_public_base_url: raw("S3_PUBLIC_BASE_URL").trim_end_matches('/').to_string(),
            s3_endpoint: text("S3_ENDPOINT", "http://localhost:9000"),
            s3_region: text("S3_REGION", "us-east-1"),
            s3_access_key_id: {
                let v = raw("S3_ACCESS_KEY_ID");
                if v.is_empty() { raw("AWS_ACCESS_KEY_ID") } else { v }
            },
            s3_secret_access_key: {
                let v = raw("S3_SECRET_ACCESS_KEY");
                if v.is_empty() { raw("AWS_SECRET_ACCESS_KEY") } else { v }
            },
            s3_force_path_style: flag("S3_FORCE_PATH_STYLE", true)?,
            s3_presign_ttl_seconds: number("S3_PRESIGN_TTL_SECONDS", 3600)?.max(60) as u64,
            s3_auto_create_bucket: flag("S3_AUTO_CREATE_BUCKET", true)?,

            max_upload_bytes: number("MAX_UPLOAD_BYTES", 10_485_760)?.max(1024) as usize,
            max_body_bytes: number("MAX_BODY_BYTES", 11_534_336)?.max(1024) as usize,
            image_max_concurrent: number("IMAGE_MAX_CONCURRENT", 4)?.max(1) as usize,
            password_hash_max_concurrent: number("PASSWORD_HASH_MAX_CONCURRENT", 4)?.max(1) as usize,
            jobs_enabled: flag("JOBS_ENABLED", true)?,
            report_max_rows: number("REPORT_MAX_ROWS", 20_000)?.max(1) as usize,
            report_timeout_seconds: number("REPORT_TIMEOUT_SECONDS", 60)?.max(1) as u64,
            report_max_concurrent: number("REPORT_MAX_CONCURRENT", 4)?.max(1) as usize,

            tenant_inactive_days,
            tenant_retention_enabled: flag("TENANT_RETENTION_ENABLED", true)?,

            platform_totp_key: raw("PLATFORM_TOTP_KEY").trim().to_string(),

            billing_trial_days: number("BILLING_TRIAL_DAYS", 14)?.max(1),
            billing_invoice_days_before: number("BILLING_INVOICE_DAYS_BEFORE", 5)?.max(1),
            billing_grace_days: number("BILLING_GRACE_DAYS", 7)?.max(1),
            mercado_pago_access_token: raw("MERCADOPAGO_ACCESS_TOKEN").trim().to_string(),
            mercado_pago_public_key: raw("MERCADOPAGO_PUBLIC_KEY").trim().to_string(),
            mercado_pago_webhook_secret: raw("MERCADOPAGO_WEBHOOK_SECRET").trim().to_string(),
            mercado_pago_api_url: text("MERCADOPAGO_API_URL", "https://api.mercadopago.com")
                .trim_end_matches('/')
                .to_string(),
            mercado_pago_notification_url: raw("MERCADOPAGO_NOTIFICATION_URL").trim().to_string(),

            expo_push_access_token: raw("EXPO_PUSH_ACCESS_TOKEN").trim().to_string(),
            expo_push_url: text("EXPO_PUSH_URL", "https://exp.host/--/api/v2/push/send"),

            fiscal_tech_cnpj: raw("FISCAL_TECH_CNPJ").trim().to_string(),
            fiscal_tech_contact: raw("FISCAL_TECH_CONTACT").trim().to_string(),
            fiscal_tech_email: raw("FISCAL_TECH_EMAIL").trim().to_string(),
            fiscal_tech_phone: raw("FISCAL_TECH_PHONE").trim().to_string(),
        })
    }
}

/// Parses Go-compatible duration strings: 5S, 500MS, 2M, 1H, or bare seconds.
pub fn parse_duration(text: &str) -> Result<Duration> {
    let upper = text.trim().to_ascii_uppercase();
    let (num_str, factor_secs) = if let Some(s) = upper.strip_suffix("MS") {
        (s, 0.001_f64)
    } else if let Some(s) = upper.strip_suffix('S') {
        (s, 1.0_f64)
    } else if let Some(s) = upper.strip_suffix('M') {
        (s, 60.0_f64)
    } else if let Some(s) = upper.strip_suffix('H') {
        (s, 3600.0_f64)
    } else {
        (upper.as_str(), 1.0_f64)
    };
    let value: f64 = num_str.trim().parse()?;
    if value < 0.0 || !value.is_finite() {
        bail!("negative or non-finite duration");
    }
    Ok(Duration::from_secs_f64(value * factor_secs))
}

/// Accepts either `postgres://` / `postgresql://` URLs or Npgsql `Host=...;Port=...;...` strings.
fn normalize_conn_string(raw: &str) -> Result<String> {
    let trimmed = raw.trim();
    if trimmed.starts_with("postgres://") || trimmed.starts_with("postgresql://") {
        return Ok(trimmed.to_string());
    }
    let mut host = String::from("localhost");
    let mut port = String::from("5432");
    let mut db = String::from("decisao");
    let mut user = String::from("decisao");
    let mut pass = String::new();
    let mut sslmode = String::new();

    for part in trimmed.split(';') {
        if part.trim().is_empty() {
            continue;
        }
        let Some((k, v)) = part.split_once('=') else {
            bail!("DATABASE_URL: '{part}' is not key=value");
        };
        let key: String = k.chars().filter(|c| !c.is_whitespace()).collect::<String>().to_ascii_lowercase();
        let val = v.trim().to_string();
        match key.as_str() {
            "host" | "server" => host = val,
            "port" => port = val,
            "database" | "db" => db = val,
            "username" | "userid" | "user" => user = val,
            "password" | "pwd" => pass = val,
            "sslmode" => sslmode = val.to_ascii_lowercase(),
            _ => {}
        }
    }
    let mut url = format!(
        "postgres://{}:{}@{}:{}/{}",
        urlencoding::encode(&user),
        urlencoding::encode(&pass),
        host,
        port,
        urlencoding::encode(&db),
    );
    if !sslmode.is_empty() {
        url.push_str(&format!("?sslmode={sslmode}"));
    }
    Ok(url)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_durations_and_npgsql_conn_string() {
        assert_eq!(parse_duration("5S").unwrap(), Duration::from_secs(5));
        assert_eq!(parse_duration("500ms").unwrap(), Duration::from_millis(500));
        assert_eq!(parse_duration("2M").unwrap(), Duration::from_secs(120));
        let url = normalize_conn_string("Host=db;Port=5432;Database=erp;Username=u;Password=p@1").unwrap();
        assert_eq!(url, "postgres://u:p%401@db:5432/erp");
    }
}
