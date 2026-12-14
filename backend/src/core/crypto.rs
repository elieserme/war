use std::sync::Arc;

use aes_gcm::{
    Aes256Gcm, Nonce,
    aead::{Aead, KeyInit},
};
use anyhow::{Context, Result, anyhow, bail};
use argon2::{
    Algorithm, Argon2, Params, Version,
    password_hash::{PasswordHash, PasswordHasher, PasswordVerifier, SaltString, rand_core::OsRng},
};
use base64::{Engine as _, engine::general_purpose::STANDARD as B64};
use hmac::{Hmac, Mac};
use rand::RngCore;
use sha1::Sha1;
use sha2::{Digest, Sha256};
use tokio::sync::Semaphore;

use crate::core::config::Settings;

/// Password hashing with OWASP Argon2id parameters (`m=19456, t=2, p=1`), bounded concurrency,
/// and transparent legacy bcrypt verification (flagging `needs_rehash` for signin upgrade).
pub struct Passwords {
    permits: Arc<Semaphore>,
    dummy_hash: String,
}

impl Passwords {
    pub fn new(max_concurrent: usize) -> Self {
        let dummy = hash_argon2_sync("decisao-dummy-timing-password")
            .expect("argon2 dummy hash");
        Self {
            permits: Arc::new(Semaphore::new(max_concurrent.max(1))),
            dummy_hash: dummy,
        }
    }

    pub async fn hash(&self, password: String) -> Result<String> {
        let _permit = self.permits.acquire().await.context("password semaphore closed")?;
        tokio::task::spawn_blocking(move || hash_argon2_sync(&password))
            .await
            .context("password hash task panicked")?
    }

    /// Verifies password against an Argon2id or legacy bcrypt hash; returns `(matches, needs_rehash)`.
    pub async fn verify(&self, password: String, encoded: String) -> Result<(bool, bool)> {
        let _permit = self.permits.acquire().await.context("password semaphore closed")?;
        tokio::task::spawn_blocking(move || {
            if encoded.starts_with("$2a$") || encoded.starts_with("$2b$") || encoded.starts_with("$2y$") {
                let ok = bcrypt::verify(&password, &encoded).unwrap_or(false);
                return Ok((ok, ok));
            }
            let parsed = match PasswordHash::new(&encoded) {
                Ok(h) => h,
                Err(_) => return Ok((false, false)),
            };
            let ok = argon2_instance().verify_password(password.as_bytes(), &parsed).is_ok();
            Ok((ok, false))
        })
        .await
        .context("password verify task panicked")?
    }

    /// Runs a dummy verification to equalize timing when a user does not exist.
    pub async fn dummy_verify(&self) {
        let _ = self.verify("wrong-password".to_string(), self.dummy_hash.clone()).await;
    }
}

fn argon2_instance() -> Argon2<'static> {
    let params = Params::new(19_456, 2, 1, Some(32)).expect("valid OWASP argon2 params");
    Argon2::new(Algorithm::Argon2id, Version::V0x13, params)
}

fn hash_argon2_sync(password: &str) -> Result<String> {
    let salt = SaltString::generate(&mut OsRng);
    let hash = argon2_instance()
        .hash_password(password.as_bytes(), &salt)
        .map_err(|e| anyhow!("argon2 hash failed: {e}"))?
        .to_string();
    Ok(hash)
}

/// AES-256-GCM sealer compatible with the Go API's `core.Sealer` (`base64(nonce[12] || ciphertext)`).
#[derive(Clone)]
pub struct Sealer {
    key: [u8; 32],
}

impl Sealer {
    pub fn from_settings(s: &Settings) -> Result<Self> {
        if !s.platform_totp_key.is_empty() {
            let decoded = B64
                .decode(&s.platform_totp_key)
                .context("PLATFORM_TOTP_KEY must be valid base64")?;
            if decoded.len() != 32 {
                bail!("PLATFORM_TOTP_KEY must decode to 32 bytes");
            }
            let mut key = [0u8; 32];
            key.copy_from_slice(&decoded);
            return Ok(Self { key });
        }
        // Fallback matching Go API: SHA-256("decisao/platform-totp\n" || private_key_pem)
        let pem = std::fs::read(&s.jwt_private_key_location)
            .or_else(|_| std::fs::read(&s.jwt_public_key_location))
            .context("Sealer requires PLATFORM_TOTP_KEY or readable JWT key file")?;
        let mut h = Sha256::new();
        h.update(b"decisao/platform-totp\n");
        h.update(&pem);
        let digest = h.finalize();
        let mut key = [0u8; 32];
        key.copy_from_slice(&digest);
        Ok(Self { key })
    }

    pub fn seal(&self, plaintext: &str) -> Result<String> {
        let cipher = Aes256Gcm::new_from_slice(&self.key).map_err(|e| anyhow!("{e}"))?;
        let mut nonce_bytes = [0u8; 12];
        rand::thread_rng().fill_bytes(&mut nonce_bytes);
        let nonce = Nonce::from_slice(&nonce_bytes);
        let ciphertext = cipher
            .encrypt(nonce, plaintext.as_bytes())
            .map_err(|e| anyhow!("seal encrypt: {e}"))?;
        let mut combined = Vec::with_capacity(12 + ciphertext.len());
        combined.extend_from_slice(&nonce_bytes);
        combined.extend_from_slice(&ciphertext);
        Ok(B64.encode(combined))
    }

    pub fn open(&self, sealed: &str) -> Result<String> {
        let combined = B64.decode(sealed).context("invalid base64 sealed value")?;
        if combined.len() < 12 + 16 {
            bail!("sealed payload too short");
        }
        let (nonce_bytes, ciphertext) = combined.split_at(12);
        let cipher = Aes256Gcm::new_from_slice(&self.key).map_err(|e| anyhow!("{e}"))?;
        let plaintext = cipher
            .decrypt(Nonce::from_slice(nonce_bytes), ciphertext)
            .map_err(|e| anyhow!("seal decrypt: {e}"))?;
        String::from_utf8(plaintext).context("sealed plaintext is not utf-8")
    }
}

/// Generates an opaque URL-safe random token (32 bytes base64url) and its hex SHA-256 hash.
pub fn new_opaque_token() -> (String, String) {
    let mut raw = [0u8; 32];
    rand::thread_rng().fill_bytes(&mut raw);
    let token = base64::engine::general_purpose::URL_SAFE_NO_PAD.encode(raw);
    let hash = sha256_hex(&token);
    (token, hash)
}

pub fn sha256_hex(input: &str) -> String {
    let mut h = Sha256::new();
    h.update(input.as_bytes());
    hex::encode(h.finalize())
}

/// RFC 6238 TOTP (SHA1, 6 digits, 30s period, ±1 step window) matching Go `core/totp.go`.
pub fn generate_totp_secret() -> String {
    let mut raw = [0u8; 20];
    rand::thread_rng().fill_bytes(&mut raw);
    data_encoding::BASE32_NOPAD.encode(&raw)
}

pub fn verify_totp(secret_base32: &str, code: &str, unix_secs: i64) -> bool {
    check_totp(secret_base32, code, unix_secs, 0).is_some()
}

/// Validates a 6-digit TOTP code with replay protection (`step > last_step`), returning the matched step.
pub fn check_totp(secret_base32: &str, code: &str, unix_secs: i64, last_step: i64) -> Option<i64> {
    let cleaned: String = code.chars().filter(|c| c.is_ascii_digit()).collect();
    if cleaned.len() != 6 {
        return None;
    }
    let key = data_encoding::BASE32_NOPAD
        .decode(secret_base32.trim().to_ascii_uppercase().as_bytes())
        .ok()?;
    let step = unix_secs / 30;
    for delta in -1..=1 {
        let candidate = step + delta;
        if candidate <= last_step || candidate < 0 {
            continue;
        }
        if let Ok(expected) = totp_at(&key, candidate as u64) {
            if constant_time_eq(cleaned.as_bytes(), expected.as_bytes()) {
                return Some(candidate);
            }
        }
    }
    None
}

pub fn totp_url(issuer: &str, email: &str, secret: &str) -> String {
    format!(
        "otpauth://totp/{}:{}?secret={}&issuer={}&algorithm=SHA1&digits=6&period=30",
        urlencoding::encode(issuer),
        urlencoding::encode(email),
        urlencoding::encode(secret),
        urlencoding::encode(issuer),
    )
}

pub fn is_recovery_code(code: &str) -> bool {
    let normalized_len = code
        .trim()
        .chars()
        .filter(|c| *c != '-' && *c != ' ')
        .count();
    normalized_len == 10
}

pub fn take_recovery_code(hashes: &[String], code: &str) -> Option<Vec<String>> {
    let target = recovery_hash(code);
    let pos = hashes.iter().position(|h| constant_time_eq(h.as_bytes(), target.as_bytes()))?;
    let mut next = hashes.to_vec();
    next.remove(pos);
    Some(next)
}

/// Password policy (contract 02 §5.2): 8..=128 chars, at least one letter and one digit, not equal to email.
pub fn password_policy_errors(password: Option<&str>, email: &str) -> Vec<String> {
    let mut errs = Vec::new();
    let len = password.map(|p| p.chars().count()).unwrap_or(0);
    if password.is_none() || len < 8 {
        errs.push("A senha deve ter ao menos 8 caracteres.".to_string());
    } else if len > 128 {
        errs.push("A senha deve ter no máximo 128 caracteres.".to_string());
    }
    if let Some(p) = password {
        let has_letter = p.chars().any(|c| c.is_alphabetic());
        let has_digit = p.chars().any(|c| c.is_numeric());
        if !has_letter || !has_digit {
            errs.push("A senha deve ter ao menos uma letra e um número.".to_string());
        }
        if !email.is_empty() && p.trim().to_lowercase() == email.trim().to_lowercase() {
            errs.push("A senha não pode ser igual ao e-mail.".to_string());
        }
    }
    errs
}

fn totp_at(key: &[u8], counter: u64) -> Result<String> {
    type HmacSha1 = Hmac<Sha1>;
    let mut mac = <HmacSha1 as Mac>::new_from_slice(key).map_err(|e| anyhow!("{e}"))?;
    mac.update(&counter.to_be_bytes());
    let hash = mac.finalize().into_bytes();
    let offset = (hash[hash.len() - 1] & 0x0f) as usize;
    let bin = ((hash[offset] as u32 & 0x7f) << 24)
        | ((hash[offset + 1] as u32) << 16)
        | ((hash[offset + 2] as u32) << 8)
        | (hash[offset + 3] as u32);
    Ok(format!("{:06}", bin % 1_000_000))
}

pub fn constant_time_eq(a: &[u8], b: &[u8]) -> bool {
    if a.len() != b.len() {
        return false;
    }
    let mut diff = 0u8;
    for (&x, &y) in a.iter().zip(b.iter()) {
        diff |= x ^ y;
    }
    diff == 0
}

const RECOVERY_CHARS: &[u8] = b"abcdefghjkmnpqrstuvwxyz23456789";

pub fn new_recovery_codes() -> (Vec<String>, Vec<String>) {
    let mut codes = Vec::with_capacity(10);
    let mut hashes = Vec::with_capacity(10);
    let limit = (256 / RECOVERY_CHARS.len() * RECOVERY_CHARS.len()) as u8;
    let mut rng = rand::thread_rng();
    let mut one = [0u8; 1];

    for _ in 0..10 {
        let mut s = String::with_capacity(11);
        let mut i = 0;
        while i < 10 {
            rng.fill_bytes(&mut one);
            if one[0] >= limit {
                continue;
            }
            if i == 5 {
                s.push('-');
            }
            s.push(RECOVERY_CHARS[(one[0] as usize) % RECOVERY_CHARS.len()] as char);
            i += 1;
        }
        hashes.push(recovery_hash(&s));
        codes.push(s);
    }
    (codes, hashes)
}

pub fn recovery_hash(code: &str) -> String {
    let normalized: String = code
        .trim()
        .chars()
        .filter(|c| *c != '-' && *c != ' ')
        .map(|c| c.to_ascii_lowercase())
        .collect();
    sha256_hex(&format!("decisao/recovery/{normalized}"))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[tokio::test]
    async fn argon2_hash_and_verify() {
        let p = Passwords::new(2);
        let h = p.hash("SenhaForte123!".into()).await.unwrap();
        assert!(h.starts_with("$argon2id$"));
        assert_eq!(p.verify("SenhaForte123!".into(), h.clone()).await.unwrap(), (true, false));
        assert_eq!(p.verify("wrong".into(), h).await.unwrap(), (false, false));
    }

    #[test]
    fn totp_and_sealer_roundtrip() {
        let secret = generate_totp_secret();
        let key = data_encoding::BASE32_NOPAD.decode(secret.as_bytes()).unwrap();
        let code = totp_at(&key, 1_700_000_000 / 30).unwrap();
        assert!(verify_totp(&secret, &code, 1_700_000_000));
        assert!(!verify_totp(&secret, "000000", 1_700_000_000));

        let sealer = Sealer { key: [42u8; 32] };
        let sealed = sealer.seal("segredo-fiscal").unwrap();
        assert_eq!(sealer.open(&sealed).unwrap(), "segredo-fiscal");
    }
}
