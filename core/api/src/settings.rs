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

    #[serde(default = "defaults::port")]
    pub port: u16,
    #[serde(default = "defaults::log_level")]
    pub log_level: String,
}

impl Settings {
    pub fn from_env() -> Result<Self, String> {
        envy::from_env::<Settings>().map_err(|e| e.to_string())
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
    pub fn port() -> u16 { 8080 }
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
