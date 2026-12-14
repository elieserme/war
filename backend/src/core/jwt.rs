use std::collections::HashMap;
use std::sync::RwLock;

use anyhow::{Context, Result, bail};
use chrono::{DateTime, Utc};
use jsonwebtoken::{Algorithm, DecodingKey, EncodingKey, Header, Validation, decode, encode};
use serde::{Deserialize, Serialize};
use uuid::Uuid;

use crate::core::{config::Settings, ids::new_id};

const VERIFIED_MAX: usize = 20_000;
const LEEWAY_SECS: u64 = 60;

#[derive(Debug, Clone)]
pub struct Claims {
    pub user_id: Uuid,
    pub email: String,
    pub company_id: String,
    pub membership_id: Option<Uuid>,
    pub session_id: Option<Uuid>,
    pub expires_at: DateTime<Utc>,
}

#[derive(Debug, Clone)]
pub struct MfaClaims {
    pub user_id: Uuid,
    pub tenant: String,
}

#[derive(Debug, Clone)]
pub struct PlatformClaims {
    pub account_id: Uuid,
    pub email: String,
    pub role: String,
    pub session_id: Uuid,
}

#[derive(Debug, Clone)]
pub struct ApprovalClaims {
    pub manager: Uuid,
    pub seller: Uuid,
    pub tenant: String,
}

#[derive(Debug, Serialize, Deserialize)]
struct ApprovalJwtClaims {
    iss: String,
    aud: String,
    sub: String,
    #[serde(rename = "for")]
    for_seller: String,
    tid: String,
    jti: String,
    iat: i64,
    nbf: i64,
    exp: i64,
}

#[derive(Debug, Serialize, Deserialize)]
struct TenantJwtClaims {
    iss: String,
    aud: String,
    sub: String,
    #[serde(default)]
    upn: String,
    #[serde(default)]
    groups: Vec<String>,
    #[serde(default)]
    tid: String,
    #[serde(default)]
    mid: Option<String>,
    #[serde(default)]
    sid: Option<String>,
    jti: String,
    iat: i64,
    nbf: i64,
    exp: i64,
}

#[derive(Debug, Serialize, Deserialize)]
struct MfaJwtClaims {
    iss: String,
    aud: String,
    sub: String,
    #[serde(default)]
    tid: String,
    jti: String,
    iat: i64,
    nbf: i64,
    exp: i64,
}

#[derive(Debug, Serialize, Deserialize)]
struct PlatformJwtClaims {
    iss: String,
    aud: String,
    sub: String,
    #[serde(default)]
    upn: String,
    role: String,
    sid: String,
    jti: String,
    iat: i64,
    nbf: i64,
    exp: i64,
}

struct VerifiedEntry {
    claims: Claims,
    cache_until: DateTime<Utc>,
}

/// RS256 JWT issuer & verifier matching the Go API's claim schema 1:1.
pub struct JwtService {
    issuer: String,
    audience: String,
    encoding: Option<EncodingKey>,
    decoding: DecodingKey,
    verified: RwLock<HashMap<String, VerifiedEntry>>,
}

impl JwtService {
    pub fn from_settings(s: &Settings) -> Result<Self> {
        let pub_pem = std::fs::read(&s.jwt_public_key_location)
            .with_context(|| format!("JWT public key {}", s.jwt_public_key_location))?;
        let decoding = DecodingKey::from_rsa_pem(&pub_pem).context("parse JWT RSA public key")?;
        let encoding = match std::fs::read(&s.jwt_private_key_location) {
            Ok(priv_pem) => Some(
                EncodingKey::from_rsa_pem(&priv_pem).context("parse JWT RSA private key")?,
            ),
            Err(_) => None,
        };
        Ok(Self {
            issuer: s.jwt_issuer.clone(),
            audience: s.jwt_audience.clone(),
            encoding,
            decoding,
            verified: RwLock::new(HashMap::new()),
        })
    }

    pub fn from_pem_pair(issuer: String, audience: String, priv_pem: &[u8], pub_pem: &[u8]) -> Result<Self> {
        Ok(Self {
            issuer,
            audience,
            encoding: Some(EncodingKey::from_rsa_pem(priv_pem)?),
            decoding: DecodingKey::from_rsa_pem(pub_pem)?,
            verified: RwLock::new(HashMap::new()),
        })
    }

    pub fn issue(
        &self,
        user: Uuid,
        email: &str,
        roles: Vec<String>,
        company: &str,
        membership: Uuid,
        session: Uuid,
        issued: DateTime<Utc>,
        expires: DateTime<Utc>,
    ) -> Result<String> {
        let Some(key) = &self.encoding else {
            bail!("no JWT private key");
        };
        let claims = TenantJwtClaims {
            iss: self.issuer.clone(),
            aud: self.audience.clone(),
            sub: user.to_string(),
            upn: email.to_string(),
            groups: roles,
            tid: company.to_string(),
            mid: Some(membership.to_string()),
            sid: Some(session.to_string()),
            jti: new_id().to_string(),
            iat: issued.timestamp(),
            nbf: issued.timestamp(),
            exp: expires.timestamp(),
        };
        Ok(encode(&Header::new(Algorithm::RS256), &claims, key)?)
    }

    pub fn validate(&self, token: &str) -> Result<Claims, &'static str> {
        let now = Utc::now();
        if let Ok(guard) = self.verified.read() {
            if let Some(hit) = guard.get(token) {
                if now < hit.cache_until {
                    return Ok(hit.claims.clone());
                }
            }
        }
        let mut validation = Validation::new(Algorithm::RS256);
        validation.set_issuer(&[&self.issuer]);
        validation.set_audience(&[&self.audience]);
        validation.leeway = LEEWAY_SECS;

        let data = decode::<TenantJwtClaims>(token, &self.decoding, &validation).map_err(|e| {
            if *e.kind() == jsonwebtoken::errors::ErrorKind::ExpiredSignature {
                "token_expired"
            } else {
                "token_invalid"
            }
        })?;
        let raw = data.claims;
        let user_id = Uuid::parse_str(&raw.sub).map_err(|_| "token_invalid")?;
        let membership_id = raw.mid.as_deref().and_then(|s| Uuid::parse_str(s).ok());
        let session_id = raw.sid.as_deref().and_then(|s| Uuid::parse_str(s).ok());
        let expires_at = DateTime::from_timestamp(raw.exp, 0).unwrap_or(now);
        let cache_until = expires_at + chrono::Duration::seconds(LEEWAY_SECS as i64);

        let claims = Claims {
            user_id,
            email: raw.upn,
            company_id: raw.tid,
            membership_id,
            session_id,
            expires_at,
        };

        if now < cache_until {
            if let Ok(mut guard) = self.verified.write() {
                if guard.len() >= VERIFIED_MAX {
                    guard.clear();
                }
                guard.insert(
                    token.to_string(),
                    VerifiedEntry {
                        claims: claims.clone(),
                        cache_until,
                    },
                );
            }
        }
        Ok(claims)
    }

    pub fn issue_mfa(&self, user: Uuid, tenant: &str, issued: DateTime<Utc>) -> Result<(String, DateTime<Utc>)> {
        let Some(key) = &self.encoding else {
            bail!("no JWT private key");
        };
        let expires = issued + chrono::Duration::minutes(5);
        let claims = MfaJwtClaims {
            iss: self.issuer.clone(),
            aud: format!("{}/mfa", self.audience),
            sub: user.to_string(),
            tid: tenant.to_string(),
            jti: new_id().to_string(),
            iat: issued.timestamp(),
            nbf: issued.timestamp(),
            exp: expires.timestamp(),
        };
        Ok((encode(&Header::new(Algorithm::RS256), &claims, key)?, expires))
    }

    pub fn validate_mfa(&self, token: &str) -> Result<MfaClaims, &'static str> {
        let mut validation = Validation::new(Algorithm::RS256);
        validation.set_issuer(&[&self.issuer]);
        let aud = format!("{}/mfa", self.audience);
        validation.set_audience(&[&aud]);
        validation.leeway = LEEWAY_SECS;

        let data = decode::<MfaJwtClaims>(token, &self.decoding, &validation).map_err(|e| {
            if *e.kind() == jsonwebtoken::errors::ErrorKind::ExpiredSignature {
                "token_expired"
            } else {
                "token_invalid"
            }
        })?;
        let user_id = Uuid::parse_str(&data.claims.sub).map_err(|_| "token_invalid")?;
        Ok(MfaClaims {
            user_id,
            tenant: data.claims.tid,
        })
    }

    pub fn issue_platform(
        &self,
        account: Uuid,
        email: &str,
        role: &str,
        session: Uuid,
        mfa: bool,
        issued: DateTime<Utc>,
        expires: DateTime<Utc>,
    ) -> Result<String> {
        let Some(key) = &self.encoding else {
            bail!("no JWT private key");
        };
        let aud = if mfa {
            format!("{}/platform-mfa", self.audience)
        } else {
            format!("{}/platform", self.audience)
        };
        let claims = PlatformJwtClaims {
            iss: self.issuer.clone(),
            aud,
            sub: account.to_string(),
            upn: email.to_string(),
            role: role.to_string(),
            sid: session.to_string(),
            jti: new_id().to_string(),
            iat: issued.timestamp(),
            nbf: issued.timestamp(),
            exp: expires.timestamp(),
        };
        Ok(encode(&Header::new(Algorithm::RS256), &claims, key)?)
    }

    pub fn validate_platform(&self, token: &str, mfa: bool) -> Result<PlatformClaims, &'static str> {
        let mut validation = Validation::new(Algorithm::RS256);
        validation.set_issuer(&[&self.issuer]);
        let aud = if mfa {
            format!("{}/platform-mfa", self.audience)
        } else {
            format!("{}/platform", self.audience)
        };
        validation.set_audience(&[&aud]);
        validation.leeway = LEEWAY_SECS;

        let data = decode::<PlatformJwtClaims>(token, &self.decoding, &validation).map_err(|e| {
            if *e.kind() == jsonwebtoken::errors::ErrorKind::ExpiredSignature {
                "token_expired"
            } else {
                "token_invalid"
            }
        })?;
        let account_id = Uuid::parse_str(&data.claims.sub).map_err(|_| "token_invalid")?;
        let session_id = Uuid::parse_str(&data.claims.sid).map_err(|_| "token_invalid")?;
        if data.claims.role != "operator" && data.claims.role != "partner" {
            return Err("token_invalid");
        }
        Ok(PlatformClaims {
            account_id,
            email: data.claims.upn,
            role: data.claims.role,
            session_id,
        })
    }

    pub fn issue_approval(
        &self,
        manager: Uuid,
        seller: Uuid,
        tenant: &str,
        issued: DateTime<Utc>,
    ) -> Result<(String, DateTime<Utc>)> {
        let Some(key) = &self.encoding else {
            bail!("no JWT private key");
        };
        let expires = issued + chrono::Duration::minutes(5);
        let claims = ApprovalJwtClaims {
            iss: self.issuer.clone(),
            aud: format!("{}/approval", self.audience),
            sub: manager.to_string(),
            for_seller: seller.to_string(),
            tid: tenant.to_string(),
            jti: new_id().to_string(),
            iat: issued.timestamp(),
            nbf: issued.timestamp(),
            exp: expires.timestamp(),
        };
        let token = encode(&Header::new(Algorithm::RS256), &claims, key)?;
        Ok((token, expires))
    }

    pub fn validate_approval(&self, token: &str) -> Result<ApprovalClaims, &'static str> {
        let mut validation = Validation::new(Algorithm::RS256);
        validation.set_issuer(&[&self.issuer]);
        let aud = format!("{}/approval", self.audience);
        validation.set_audience(&[&aud]);
        validation.leeway = LEEWAY_SECS;

        let data = decode::<ApprovalJwtClaims>(token, &self.decoding, &validation).map_err(|e| {
            if *e.kind() == jsonwebtoken::errors::ErrorKind::ExpiredSignature {
                "token_expired"
            } else {
                "token_invalid"
            }
        })?;
        let manager = Uuid::parse_str(&data.claims.sub).map_err(|_| "token_invalid")?;
        let seller = Uuid::parse_str(&data.claims.for_seller).map_err(|_| "token_invalid")?;
        if data.claims.tid.is_empty() {
            return Err("token_invalid");
        }
        Ok(ApprovalClaims {
            manager,
            seller,
            tenant: data.claims.tid,
        })
    }
}
