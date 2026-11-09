//! The settings of the API, read from the environment (docs/02-api.md §4): the same names
//! as the Go and .NET APIs. No profiles and no `.env`; an invalid value stops the start with
//! the name of the variable.

use std::time::Duration;

use serde::Deserialize;

#[derive(Debug, Clone, Deserialize)]
pub struct Settings {
    #[serde(default = "defaults::database_url")]
    pub database_url: String,
    /// The owner of the tables, for the migrations at start; empty: `DATABASE_URL` migrates.
    /// With it, the API runs as a role granted the rows only, so it cannot turn the row level
    /// security off.
    #[serde(default)]
    pub database_migration_url: String,
    /// A superuser, for what the owner may not do after the migrations at start
    /// (migration/src/privileged.sql: the searches on their indexes under the row level
    /// security); empty: not applied, and the start warns while it is missing
    #[serde(default)]
    pub database_admin_url: String,
    #[serde(default = "defaults::max_connections")]
    pub database_max_connections: u32,
    #[serde(default = "defaults::acquisition", deserialize_with = "duration")]
    pub database_acquisition_timeout: Duration,
    #[serde(default = "defaults::yes")]
    pub migrate_at_start: bool,

    #[serde(default = "defaults::web_url")]
    pub web_url: String,
    #[serde(default = "defaults::admin_url")]
    pub admin_url: String,
    #[serde(default)]
    pub cors_enabled: bool,
    #[serde(default = "defaults::max_body")]
    pub max_body_bytes: usize,

    #[serde(default = "defaults::issuer")]
    pub jwt_issuer: String,
    #[serde(default = "defaults::audience")]
    pub jwt_audience: String,
    #[serde(default = "defaults::private_key")]
    pub jwt_private_key_location: String,
    #[serde(default = "defaults::public_key")]
    pub jwt_public_key_location: String,
    #[serde(default = "defaults::access_ttl")]
    pub jwt_access_ttl_seconds: u64,

    #[serde(default = "defaults::refresh_ttl")]
    pub refresh_token_ttl_days: i64,
    #[serde(default = "defaults::invite_ttl")]
    pub invite_ttl_hours: i64,
    #[serde(default = "defaults::reset_ttl")]
    pub password_reset_ttl_minutes: i64,
    #[serde(default = "defaults::four")]
    pub password_hash_max_concurrent: usize,

    /// s3 (any S3 compatible service) or memory (the tests)
    #[serde(default = "defaults::storage_backend")]
    pub storage_backend: String,
    #[serde(default = "defaults::bucket")]
    pub s3_bucket: String,
    #[serde(default)]
    pub s3_public_base_url: String,
    #[serde(default = "defaults::s3_endpoint")]
    pub s3_endpoint: String,
    #[serde(default = "defaults::region")]
    pub s3_region: String,
    #[serde(default)]
    pub s3_access_key_id: String,
    #[serde(default)]
    pub s3_secret_access_key: String,
    #[serde(default = "defaults::yes")]
    pub s3_force_path_style: bool,
    #[serde(default = "defaults::presign_ttl")]
    pub s3_presign_ttl_seconds: u64,
    #[serde(default = "defaults::max_upload")]
    pub max_upload_bytes: usize,
    #[serde(default = "defaults::four")]
    pub image_max_concurrent: usize,

    /// The most rows a report emits (422 report_too_large above it)
    #[serde(default = "defaults::report_rows")]
    pub report_max_rows: usize,
    /// How long a PDF waits for its turn (503 after it)
    #[serde(default = "defaults::report_timeout")]
    pub report_timeout_seconds: u64,
    /// The PDFs rendered at once
    #[serde(default = "defaults::four")]
    pub report_max_concurrent: usize,

    /// The write transactions of a company at once (02 §3.2)
    #[serde(default = "defaults::write_slots")]
    pub tenant_write_max_concurrent: usize,

    /// The lookups of CEP, CNPJ, cities and banks; off, they answer 503
    #[serde(default = "defaults::yes")]
    pub external_lookups_enabled: bool,
    #[serde(default = "defaults::brasilapi_url")]
    pub brasilapi_url: String,
    #[serde(default = "defaults::viacep_url")]
    pub viacep_url: String,
    #[serde(default = "defaults::ibge_url")]
    pub ibge_url: String,

    /// The sender of the e-mails
    #[serde(default = "defaults::mail_from")]
    pub mail_from: String,
    #[serde(default = "defaults::smtp_host")]
    pub smtp_host: String,
    #[serde(default = "defaults::smtp_port")]
    pub smtp_port: u16,
    #[serde(default)]
    pub smtp_username: String,
    #[serde(default)]
    pub smtp_password: String,
    /// STARTTLS
    #[serde(default)]
    pub smtp_tls: bool,
    /// The e-mails kept in memory and logged, not sent (tests and development)
    #[serde(default)]
    pub mail_mock: bool,
    /// The days without access after which a company is deleted (at least 15: the warnings
    /// go 14 and 7 days before)
    #[serde(default = "defaults::inactive_days")]
    pub tenant_inactive_days: i64,
    #[serde(default = "defaults::yes")]
    pub tenant_retention_enabled: bool,

    #[serde(default = "defaults::port")]
    pub port: u16,
    #[serde(default = "defaults::log_level")]
    pub log_level: String,
}

impl Settings {
    pub fn from_env() -> Result<Self, String> {
        let settings = envy::from_env::<Settings>().map_err(|e| e.to_string())?;
        if settings.tenant_inactive_days < 15 {
            return Err("TENANT_INACTIVE_DAYS must be at least 15 (the warnings go 14 and 7 days before)".into());
        }
        Ok(settings)
    }

    /// The storage of the files (STORAGE_BACKEND): S3 keys fall back to AWS_ACCESS_KEY_ID and
    /// AWS_SECRET_ACCESS_KEY, as in the other APIs
    pub fn images(&self) -> Result<service::images::Images, String> {
        use service::images::{Images, S3Settings, Storage};
        let storage = match self.storage_backend.as_str() {
            "memory" => Storage::memory(),
            "s3" => {
                let aws = |name: &str| std::env::var(name).unwrap_or_default();
                let or = |value: &str, name: &str| if value.is_empty() { aws(name) } else { value.to_string() };
                Storage::s3(&S3Settings {
                    endpoint: self.s3_endpoint.clone(),
                    bucket: self.s3_bucket.clone(),
                    region: self.s3_region.clone(),
                    access_key_id: or(&self.s3_access_key_id, "AWS_ACCESS_KEY_ID"),
                    secret_access_key: or(&self.s3_secret_access_key, "AWS_SECRET_ACCESS_KEY"),
                    force_path_style: self.s3_force_path_style,
                    public_base_url: self.s3_public_base_url.clone(),
                })?
            }
            other => return Err(format!("STORAGE_BACKEND: {other:?} is not s3 or memory")),
        };
        Ok(Images::new(storage, self.image_max_concurrent, self.max_upload_bytes,
            std::time::Duration::from_secs(self.s3_presign_ttl_seconds)))
    }

    /// Who sends the e-mails: SMTP, or the mock with MAIL_MOCK
    pub fn mailer(&self) -> Result<service::mail::Mailer, String> {
        use service::mail::{Mailer, SmtpSettings};
        if self.mail_mock {
            return Ok(Mailer::mock());
        }
        Mailer::smtp(&SmtpSettings { host: self.smtp_host.clone(), port: self.smtp_port, username: self.smtp_username.clone(),
            password: self.smtp_password.clone(), tls: self.smtp_tls, from: self.mail_from.clone() })
    }

    /// The URL of the migrations: `DATABASE_MIGRATION_URL`, or `DATABASE_URL`
    pub fn migration_url(&self) -> &str {
        if self.database_migration_url.trim().is_empty() { &self.database_url } else { &self.database_migration_url }
    }
}

mod defaults {
    use std::time::Duration;

    pub fn database_url() -> String { "postgres://decisao_core_app:decisao@localhost:5435/decisao_core".into() }
    pub fn max_connections() -> u32 { 20 }
    pub fn acquisition() -> Duration { Duration::from_secs(5) }
    pub fn yes() -> bool { true }
    pub fn web_url() -> String { "http://localhost:5174".into() }
    pub fn admin_url() -> String { "http://localhost:5173".into() }
    pub fn max_body() -> usize { 11_534_336 }
    pub fn issuer() -> String { "https://decisao.net/issuer".into() }
    pub fn audience() -> String { "decisao-clients".into() }
    pub fn private_key() -> String { "/run/secrets/jwt-private.pem".into() }
    pub fn public_key() -> String { "/run/secrets/jwt-public.pem".into() }
    pub fn access_ttl() -> u64 { 900 }
    pub fn refresh_ttl() -> i64 { 30 }
    pub fn invite_ttl() -> i64 { 72 }
    pub fn reset_ttl() -> i64 { 30 }
    pub fn four() -> usize { 4 }
    pub fn report_rows() -> usize { 20_000 }
    pub fn mail_from() -> String { "decisao.net <nao-responda@decisao.net>".into() }
    pub fn smtp_host() -> String { "localhost".into() }
    pub fn brasilapi_url() -> String { "https://brasilapi.com.br/api".into() }
    pub fn viacep_url() -> String { "https://viacep.com.br".into() }
    pub fn ibge_url() -> String { "https://servicodados.ibge.gov.br".into() }
    pub fn smtp_port() -> u16 { 1025 }
    pub fn inactive_days() -> i64 { 90 }
    pub fn write_slots() -> usize { 4 }
    pub fn report_timeout() -> u64 { 60 }
    pub fn port() -> u16 { 8080 }
    pub fn storage_backend() -> String { "s3".into() }
    pub fn bucket() -> String { "erp-files".into() }
    pub fn s3_endpoint() -> String { "http://localhost:9000".into() }
    pub fn region() -> String { "us-east-1".into() }
    pub fn presign_ttl() -> u64 { 3600 }
    pub fn max_upload() -> usize { 10_485_760 }
    pub fn log_level() -> String { "info".into() }
}

/// A duration as the other APIs write it: 5S, 500MS, 2M, 1H
fn duration<'de, D: serde::Deserializer<'de>>(d: D) -> Result<Duration, D::Error> {
    let text = String::deserialize(d)?;
    parse_duration(&text).ok_or_else(|| serde::de::Error::custom(format!("{text} is not a duration such as 5S")))
}

pub fn parse_duration(text: &str) -> Option<Duration> {
    let t = text.trim().to_ascii_uppercase();
    let split = t.find(|c: char| !c.is_ascii_digit())?;
    let (n, unit) = t.split_at(split);
    let n: u64 = n.parse().ok()?;
    match unit {
        "MS" => Some(Duration::from_millis(n)),
        "S" => Some(Duration::from_secs(n)),
        "M" => Some(Duration::from_secs(n * 60)),
        "H" => Some(Duration::from_secs(n * 3600)),
        _ => None,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn durations() {
        assert_eq!(parse_duration("5S"), Some(Duration::from_secs(5)));
        assert_eq!(parse_duration("500ms"), Some(Duration::from_millis(500)));
        assert_eq!(parse_duration("2M"), Some(Duration::from_secs(120)));
        assert_eq!(parse_duration("1H"), Some(Duration::from_secs(3600)));
        assert_eq!(parse_duration("5"), None);
        assert_eq!(parse_duration("S"), None);
    }
}
