//! The access tokens: JWT RS256 with the keys of `JWT_PRIVATE_KEY_LOCATION` and
//! `JWT_PUBLIC_KEY_LOCATION`, the same claims as the Go and .NET APIs (docs/02-api.md §5.1).
//! A signature is checked once: the text of a valid token stays in a cache (up to 20 000
//! tokens) with its claims until it expires.

use std::time::{Duration, SystemTime, UNIX_EPOCH};

use jsonwebtoken::errors::ErrorKind;
use jsonwebtoken::{Algorithm, DecodingKey, EncodingKey, Header, Validation, decode, encode};
use moka::future::Cache;
use moka::Expiry;
use serde::{Deserialize, Serialize};
use uuid::Uuid;

use crate::settings::Settings;

const LEEWAY: u64 = 60;
const VERIFIED_MAX: u64 = 20_000;

/// The claims of an access token
#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct Claims {
    pub iss: String,
    pub aud: String,
    /// The user
    pub sub: Uuid,
    pub upn: String,
    /// The company (tenant)
    #[serde(default)]
    pub tid: String,
    /// The membership
    #[serde(default)]
    pub mid: Option<Uuid>,
    #[serde(default)]
    pub groups: Vec<String>,
    /// The session (refresh token family)
    #[serde(default)]
    pub sid: Option<Uuid>,
    pub iat: u64,
    pub nbf: u64,
    pub exp: u64,
    pub jti: Uuid,
}

/// Why a token was refused
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Refusal {
    Expired,
    Invalid,
}

impl Refusal {
    pub fn code(self) -> &'static str {
        match self {
            Refusal::Expired => "token_expired",
            Refusal::Invalid => "token_invalid",
        }
    }
}

struct UntilExpiry;

impl Expiry<String, Claims> for UntilExpiry {
    fn expire_after_create(&self, _: &String, claims: &Claims, _: std::time::Instant) -> Option<Duration> {
        Some(Duration::from_secs((claims.exp + LEEWAY).saturating_sub(now())))
    }
}

pub struct Jwt {
    issuer: String,
    audience: String,
    ttl: u64,
    decoding: DecodingKey,
    encoding: Option<EncodingKey>,
    validation: Validation,
    verified: Cache<String, Claims>,
}

/// A new access token of a membership
pub struct Grant<'a> {
    pub user: Uuid,
    pub email: &'a str,
    pub roles: &'a [String],
    pub company: &'a str,
    pub membership: Uuid,
    pub session: Uuid,
}

impl Jwt {
    pub fn new(settings: &Settings) -> Result<Self, String> {
        let public = std::fs::read(&settings.jwt_public_key_location)
            .map_err(|e| format!("JWT public key {}: {e}", settings.jwt_public_key_location))?;
        let decoding = DecodingKey::from_rsa_pem(&public)
            .map_err(|e| format!("JWT public key {}: {e}", settings.jwt_public_key_location))?;
        // The private key only where tokens are issued
        let encoding = match std::fs::read(&settings.jwt_private_key_location) {
            Ok(pem) => Some(EncodingKey::from_rsa_pem(&pem)
                .map_err(|e| format!("JWT private key {}: {e}", settings.jwt_private_key_location))?),
            Err(_) => None,
        };
        let mut validation = Validation::new(Algorithm::RS256);
        validation.set_issuer(&[&settings.jwt_issuer]);
        validation.set_audience(&[&settings.jwt_audience]);
        validation.set_required_spec_claims(&["exp", "iss", "aud", "sub"]);
        validation.leeway = LEEWAY;
        validation.validate_nbf = true;
        Ok(Self {
            issuer: settings.jwt_issuer.clone(),
            audience: settings.jwt_audience.clone(),
            ttl: settings.jwt_access_ttl_seconds,
            decoding,
            encoding,
            validation,
            verified: Cache::builder().max_capacity(VERIFIED_MAX).expire_after(UntilExpiry).build(),
        })
    }

    /// The access token and its expiry (epoch seconds)
    pub fn issue(&self, grant: &Grant) -> Result<(String, u64), String> {
        let key = self.encoding.as_ref().ok_or("no JWT private key")?;
        let iat = now();
        let claims = Claims {
            iss: self.issuer.clone(),
            aud: self.audience.clone(),
            sub: grant.user,
            upn: grant.email.to_string(),
            tid: grant.company.to_string(),
            mid: Some(grant.membership),
            groups: grant.roles.to_vec(),
            sid: Some(grant.session),
            iat,
            nbf: iat,
            exp: iat + self.ttl,
            jti: Uuid::now_v7(),
        };
        let token = encode(&Header::new(Algorithm::RS256), &claims, key).map_err(|e| e.to_string())?;
        Ok((token, claims.exp))
    }

    pub async fn verify(&self, token: &str) -> Result<Claims, Refusal> {
        if let Some(claims) = self.verified.get(token).await {
            return Ok(claims);
        }
        let claims = decode::<Claims>(token, &self.decoding, &self.validation)
            .map_err(|e| match e.kind() {
                ErrorKind::ExpiredSignature => Refusal::Expired,
                _ => Refusal::Invalid,
            })?
            .claims;
        self.verified.insert(token.to_string(), claims.clone()).await;
        Ok(claims)
    }
}

fn now() -> u64 {
    SystemTime::now().duration_since(UNIX_EPOCH).map(|d| d.as_secs()).unwrap_or_default()
}
