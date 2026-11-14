//! Passwords and opaque tokens (docs/02-api.md §5.2): Argon2id with m=19456 KiB, t=2, p=1 and
//! a random salt, as a PHC string in the format of the earlier APIs; BCrypt hashes (`$2…`) are
//! still accepted and replaced at the signin. At most PASSWORD_HASH_MAX_CONCURRENT hashes run
//! at once, off the async threads, so a burst of signins waits instead of taking the memory.

use std::sync::{Arc, OnceLock};

use argon2::password_hash::rand_core::OsRng;
use argon2::password_hash::{PasswordHash, PasswordHasher, PasswordVerifier, SaltString};
use argon2::{Algorithm, Argon2, Params, Version};
use base64::Engine;
use sha2::{Digest, Sha256};
use tokio::sync::Semaphore;

const PHC_PREFIX: &str = "$argon2id$v=19$m=19456,t=2,p=1$";

fn argon() -> Argon2<'static> {
    Argon2::new(Algorithm::Argon2id, Version::V0x13, Params::new(19456, 2, 1, Some(32)).expect("argon2 params"))
}

#[derive(Clone)]
pub struct Passwords {
    permits: Arc<Semaphore>,
    dummy: Arc<OnceLock<String>>,
}

impl Passwords {
    pub fn new(max_concurrent: usize) -> Self {
        Self { permits: Arc::new(Semaphore::new(max_concurrent.max(1))), dummy: Arc::new(OnceLock::new()) }
    }

    async fn limited<T: Send + 'static>(&self, work: impl FnOnce() -> T + Send + 'static) -> T {
        let _permit = self.permits.acquire().await.expect("semaphore");
        tokio::task::spawn_blocking(work).await.expect("password work")
    }

    pub async fn hash(&self, password: &str) -> String {
        let password = password.to_string();
        self.limited(move || hash(&password)).await
    }

    pub async fn matches(&self, password: &str, hash: &str) -> bool {
        let (password, hash) = (password.to_string(), hash.to_string());
        self.limited(move || matches(&password, &hash)).await
    }

    /// The work of a match without a user, so an unknown e-mail costs the same time
    pub async fn match_dummy(&self, password: &str) {
        let dummy = self.dummy.get_or_init(|| hash("dummy-password-0")).clone();
        self.matches(password, &dummy).await;
    }
}

pub fn hash(password: &str) -> String {
    let salt = SaltString::generate(&mut OsRng);
    argon().hash_password(password.as_bytes(), &salt).expect("argon2 hash").to_string()
}

pub fn matches(password: &str, hash: &str) -> bool {
    if hash.starts_with("$2") {
        return bcrypt::verify(password, hash).unwrap_or(false);
    }
    PasswordHash::new(hash).is_ok_and(|parsed| {
        parsed.algorithm == Algorithm::Argon2id.ident() && Argon2::default().verify_password(password.as_bytes(), &parsed).is_ok()
    })
}

pub fn needs_rehash(hash: &str) -> bool {
    !hash.starts_with(PHC_PREFIX)
}

/// The rules of a password: 8 to 128 characters, a letter and a number, not the e-mail
pub fn policy_errors(password: Option<&str>, email: &str) -> Vec<String> {
    let mut errors = Vec::new();
    let length = password.map_or(0, |p| p.chars().count());
    if password.is_none() || length < 8 {
        errors.push("A senha deve ter ao menos 8 caracteres.".into());
    } else if length > 128 {
        errors.push("A senha deve ter no máximo 128 caracteres.".into());
    }
    if let Some(p) = password {
        if !p.chars().any(char::is_alphabetic) || !p.chars().any(char::is_numeric) {
            errors.push("A senha deve ter ao menos uma letra e um número.".into());
        }
        if !email.is_empty() && p.trim().to_lowercase() == email.trim().to_lowercase() {
            errors.push("A senha não pode ser igual ao e-mail.".into());
        }
    }
    errors
}

/// An opaque token (refresh, invitation, password reset): 32 random bytes, base64url
pub fn new_token() -> String {
    base64::engine::general_purpose::URL_SAFE_NO_PAD.encode(rand::random::<[u8; 32]>())
}

/// The SHA-256 of a token, as it is stored
pub fn token_hash(token: &str) -> String {
    format!("{:x}", Sha256::digest(token.as_bytes()))
}

pub fn normalize_email(email: &str) -> String {
    email.trim().to_lowercase()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn hashes_in_the_format_of_the_earlier_apis() {
        let h = hash("senha-forte-1");
        assert!(h.starts_with(PHC_PREFIX));
        assert!(matches("senha-forte-1", &h));
        assert!(!matches("senha-forte-2", &h));
        assert!(!needs_rehash(&h));
        let old = bcrypt::hash("senha-forte-1", 4).unwrap();
        assert!(matches("senha-forte-1", &old) && needs_rehash(&old));
    }

    #[test]
    fn the_policy() {
        assert_eq!(policy_errors(Some("abc"), "").len(), 2);
        assert!(policy_errors(Some("senha-forte-1"), "a@b.c").is_empty());
        assert_eq!(policy_errors(Some("maria1@x.com"), "MARIA1@x.com"), vec!["A senha não pode ser igual ao e-mail.".to_string()]);
        assert_eq!(token_hash("x"), "2d711642b726b04401627ca9fbac32f5c8530fb1903cc4db02258717921a4881");
    }
}
