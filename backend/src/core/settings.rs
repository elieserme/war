use std::time::Duration;

/// The configuration of the API, from the environment (02 §4), with the same names and
/// defaults as the former Quarkus and .NET APIs.
#[derive(Clone, Debug)]
pub struct Settings {
    pub database_url: String,
    pub database_max_connections: u32,
    /// How many pools of companies (one per schema) are kept open at once
    pub database_company_pools: u64,
    pub database_acquisition_timeout: Duration,
    pub migrate_at_start: bool,
    pub jwt_private_key_location: String,
    pub jwt_public_key_location: String,
    pub jwt_issuer: String,
    pub jwt_audience: String,
    pub access_token_ttl_seconds: i64,
    pub refresh_token_ttl_days: i64,
    pub invite_ttl_hours: i64,
    pub password_reset_ttl_minutes: i64,
    pub web_url: String,
    pub admin_url: String,
    pub cors_enabled: bool,
    pub external_lookups_enabled: bool,
    pub brasilapi_url: String,
    pub viacep_url: String,
    pub ibge_url: String,
    pub mail_from: String,
    pub smtp_host: String,
    pub smtp_port: u16,
    pub smtp_username: Option<String>,
    pub smtp_password: Option<String>,
    pub smtp_tls: bool,
    pub mail_mock: bool,
    pub storage_backend: String,
    pub s3_bucket: String,
    pub s3_public_base_url: Option<String>,
    pub s3_endpoint: String,
    pub s3_region: String,
    pub s3_access_key_id: Option<String>,
    pub s3_secret_access_key: Option<String>,
    pub s3_force_path_style: bool,
    pub s3_presign_ttl_seconds: u64,
    pub max_upload_bytes: usize,
    pub max_body_bytes: usize,
    pub image_max_concurrent: usize,
    /// Argon2id hashes computed at once (each takes 19 MiB); the others wait their turn
    pub password_hash_max_concurrent: usize,
    /// Write transactions of one company at once; the others wait for a slot without holding
    /// a connection, so a burst of one company leaves the pool to the others
    pub tenant_write_max_concurrent: usize,
    pub jobs_enabled: bool,
    /// Above it, a report answers 422 report_too_large (02 §17)
    pub report_max_rows: usize,
    pub report_timeout_seconds: u64,
    /// PDFs rendered at once by the instance
    pub report_max_concurrent: usize,
    pub port: u16,
}

impl Settings {
    pub fn from_env() -> Result<Self, String> {
        Self::from(|name| std::env::var(name).ok())
    }

    /// From any source of variables (the environment, or a map in the tests)
    pub fn from(get: impl Fn(&str) -> Option<String>) -> Result<Self, String> {
        let text = |name: &str, fallback: &str| {
            get(name)
                .filter(|v| !v.is_empty())
                .unwrap_or_else(|| fallback.to_string())
        };
        let optional = |name: &str| get(name).filter(|v| !v.is_empty());
        let number = |name: &str, fallback: i64| -> Result<i64, String> {
            text(name, &fallback.to_string())
                .trim()
                .parse::<i64>()
                .map_err(|_| format!("{name} must be a number"))
        };
        let flag = |name: &str, fallback: bool| -> Result<bool, String> {
            match text(name, if fallback { "true" } else { "false" })
                .trim()
                .to_ascii_lowercase()
                .as_str()
            {
                "true" => Ok(true),
                "false" => Ok(false),
                _ => Err(format!("{name} must be true or false")),
            }
        };
        Ok(Settings {
            database_url: text(
                "DATABASE_URL",
                "postgres://decisao:decisao@localhost:5432/decisao",
            ),
            database_max_connections: number("DATABASE_MAX_CONNECTIONS", 20)? as u32,
            database_company_pools: number("DATABASE_COMPANY_POOLS", 32)? as u64,
            database_acquisition_timeout: duration(&text("DATABASE_ACQUISITION_TIMEOUT", "5S"))
                .ok_or("DATABASE_ACQUISITION_TIMEOUT must be a duration such as 5S")?,
            migrate_at_start: flag("MIGRATE_AT_START", true)?,
            jwt_private_key_location: text(
                "JWT_PRIVATE_KEY_LOCATION",
                "/run/secrets/jwt-private.pem",
            ),
            jwt_public_key_location: text("JWT_PUBLIC_KEY_LOCATION", "/run/secrets/jwt-public.pem"),
            jwt_issuer: text("JWT_ISSUER", "https://decisao.net/issuer"),
            jwt_audience: text("JWT_AUDIENCE", "decisao-clients"),
            access_token_ttl_seconds: number("JWT_ACCESS_TTL_SECONDS", 900)?,
            refresh_token_ttl_days: number("REFRESH_TOKEN_TTL_DAYS", 30)?,
            invite_ttl_hours: number("INVITE_TTL_HOURS", 72)?,
            password_reset_ttl_minutes: number("PASSWORD_RESET_TTL_MINUTES", 30)?,
            web_url: text("WEB_URL", "http://localhost:5174"),
            admin_url: text("ADMIN_URL", "http://localhost:5173"),
            cors_enabled: flag("CORS_ENABLED", false)?,
            external_lookups_enabled: flag("EXTERNAL_LOOKUPS_ENABLED", true)?,
            brasilapi_url: text("BRASILAPI_URL", "https://brasilapi.com.br/api"),
            viacep_url: text("VIACEP_URL", "https://viacep.com.br"),
            ibge_url: text("IBGE_URL", "https://servicodados.ibge.gov.br"),
            mail_from: text("MAIL_FROM", "decisao.net <nao-responda@decisao.net>"),
            smtp_host: text("SMTP_HOST", "localhost"),
            smtp_port: number("SMTP_PORT", 1025)? as u16,
            smtp_username: optional("SMTP_USERNAME"),
            smtp_password: optional("SMTP_PASSWORD"),
            smtp_tls: flag("SMTP_TLS", false)?,
            mail_mock: flag("MAIL_MOCK", false)?,
            storage_backend: text("STORAGE_BACKEND", "s3"),
            s3_bucket: text("S3_BUCKET", "erp-files"),
            s3_public_base_url: optional("S3_PUBLIC_BASE_URL")
                .map(|url| url.trim_end_matches('/').to_string()),
            s3_endpoint: text("S3_ENDPOINT", "http://localhost:9000"),
            s3_region: text("S3_REGION", "us-east-1"),
            s3_access_key_id: optional("S3_ACCESS_KEY_ID")
                .or_else(|| optional("AWS_ACCESS_KEY_ID")),
            s3_secret_access_key: optional("S3_SECRET_ACCESS_KEY")
                .or_else(|| optional("AWS_SECRET_ACCESS_KEY")),
            s3_force_path_style: flag("S3_FORCE_PATH_STYLE", true)?,
            s3_presign_ttl_seconds: number("S3_PRESIGN_TTL_SECONDS", 3600)? as u64,
            max_upload_bytes: number("MAX_UPLOAD_BYTES", 10_485_760)? as usize,
            max_body_bytes: number("MAX_BODY_BYTES", 11_534_336)? as usize,
            image_max_concurrent: number("IMAGE_MAX_CONCURRENT", 4)?.max(1) as usize,
            password_hash_max_concurrent: number("PASSWORD_HASH_MAX_CONCURRENT", 4)?.max(1)
                as usize,
            tenant_write_max_concurrent: number("TENANT_WRITE_MAX_CONCURRENT", 4)?.max(1) as usize,
            jobs_enabled: flag("JOBS_ENABLED", true)?,
            report_max_rows: number("REPORT_MAX_ROWS", 20_000)?.max(1) as usize,
            report_timeout_seconds: number("REPORT_TIMEOUT_SECONDS", 60)?.max(1) as u64,
            report_max_concurrent: number("REPORT_MAX_CONCURRENT", 4)?.max(1) as usize,
            port: number("PORT", 8080)? as u16,
        })
    }

    /// DATABASE_URL as a postgres:// URL, or in the keyword form of Npgsql
    /// (Host=db;Port=5432;Database=decisao;Username=decisao;Password=...), as the former .NET
    /// API took it
    pub fn connect_url(&self) -> Result<String, String> {
        let url = self.database_url.trim();
        if url.starts_with("postgres://") || url.starts_with("postgresql://") {
            return url::Url::parse(url)
                .map(|u| u.to_string())
                .map_err(|e| format!("DATABASE_URL: {e}"));
        }
        let mut parsed = url::Url::parse("postgres://localhost").expect("a URL");
        let mut port = 5432;
        let mut ssl_mode = None;
        for part in url.split(';').filter(|p| !p.trim().is_empty()) {
            let (key, value) = part
                .split_once('=')
                .ok_or_else(|| format!("DATABASE_URL: '{part}' is not key=value"))?;
            let value = value.trim();
            match key.trim().to_ascii_lowercase().replace(' ', "").as_str() {
                "host" | "server" => parsed
                    .set_host(Some(value))
                    .map_err(|_| "DATABASE_URL: bad host")?,
                "port" => port = value.parse().map_err(|_| "DATABASE_URL: bad port")?,
                "database" | "db" => parsed.set_path(&format!("/{value}")),
                "username" | "userid" | "user" => parsed
                    .set_username(value)
                    .map_err(|_| "DATABASE_URL: bad username")?,
                "password" | "pwd" => parsed
                    .set_password(Some(value))
                    .map_err(|_| "DATABASE_URL: bad password")?,
                "sslmode" => {
                    let mode = value.to_ascii_lowercase();
                    if ![
                        "disable",
                        "allow",
                        "prefer",
                        "require",
                        "verify-ca",
                        "verify-full",
                    ]
                    .contains(&mode.as_str())
                    {
                        return Err("DATABASE_URL: bad SSL Mode".into());
                    }
                    ssl_mode = Some(mode);
                }
                // Pooling, timeouts and the like are set from the other variables
                _ => {}
            }
        }
        parsed
            .set_port(Some(port))
            .map_err(|_| "DATABASE_URL: bad port")?;
        if let Some(mode) = ssl_mode {
            parsed.query_pairs_mut().append_pair("sslmode", &mode);
        }
        Ok(parsed.to_string())
    }
}

/// 5S, 500MS, 2M, 1H, as Quarkus writes durations; a bare number is seconds
pub fn duration(text: &str) -> Option<Duration> {
    let upper = text.trim().to_ascii_uppercase();
    let (number, unit) = if let Some(n) = upper.strip_suffix("MS") {
        (n, 0.001)
    } else if let Some(n) = upper.strip_suffix('S') {
        (n, 1.0)
    } else if let Some(n) = upper.strip_suffix('M') {
        (n, 60.0)
    } else if let Some(n) = upper.strip_suffix('H') {
        (n, 3600.0)
    } else {
        (upper.as_str(), 1.0)
    };
    let value = number.trim().parse::<f64>().ok()?;
    (value >= 0.0).then(|| Duration::from_secs_f64(value * unit))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn durations() {
        assert_eq!(duration("5S"), Some(Duration::from_secs(5)));
        assert_eq!(duration("500ms"), Some(Duration::from_millis(500)));
        assert_eq!(duration("2M"), Some(Duration::from_secs(120)));
        assert_eq!(duration("3"), Some(Duration::from_secs(3)));
        assert_eq!(duration("x"), None);
    }

    #[test]
    fn npgsql_connection_strings() {
        let settings = Settings::from(|name| {
            (name == "DATABASE_URL")
                .then(|| "Host=db;Port=5433;Database=erp;Username=app;Password=secret".to_string())
        })
        .unwrap();
        assert_eq!(
            settings.connect_url().unwrap(),
            "postgres://app:secret@db:5433/erp"
        );
    }
}
