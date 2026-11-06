use argon2::{Algorithm, Argon2, Block, Params, Version};
use base64::Engine;
use base64::engine::general_purpose::{STANDARD_NO_PAD, URL_SAFE_NO_PAD};
use chrono::{DateTime, Utc};
use jsonwebtoken::errors::ErrorKind;
use jsonwebtoken::{DecodingKey, EncodingKey, Header, Validation, decode, encode};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::sync::atomic::{AtomicU64, AtomicUsize, Ordering};
use std::sync::{Arc, Mutex, OnceLock};
use std::time::{Duration, Instant};
use tokio::sync::Semaphore;
use uuid::Uuid;

use super::ids;
use super::settings::Settings;

/// Access tokens (02 §5.1): RS256 JWTs with the user (sub, upn), the company (tid), the
/// membership (mid), the session (sid) and the roles (groups)
pub struct Jwt {
    issuer: String,
    audience: String,
    decoding: DecodingKey,
    encoding: Option<EncodingKey>,
    /// The tokens already verified, by their text, with their claims and expiry (exp)
    verified: moka::sync::Cache<String, (Claims, i64)>,
}

/// At most this many verified tokens are kept (the oldest go first)
const VERIFIED_MAX: u64 = 20_000;

#[derive(Serialize, Deserialize)]
struct TokenClaims {
    iss: String,
    aud: String,
    sub: String,
    upn: String,
    groups: Vec<String>,
    tid: String,
    mid: String,
    sid: String,
    jti: String,
    iat: i64,
    nbf: i64,
    exp: i64,
}

#[derive(Deserialize)]
struct ReadClaims {
    exp: i64,
    sub: Option<String>,
    upn: Option<String>,
    tid: Option<String>,
    mid: Option<String>,
    sid: Option<String>,
}

/// The claims of a valid token
#[derive(Clone, Debug)]
pub struct Claims {
    pub user_id: Uuid,
    pub email: Option<String>,
    pub company_id: Option<String>,
    pub membership_id: Option<Uuid>,
    pub session_id: Option<Uuid>,
}

impl Jwt {
    pub fn new(settings: &Settings) -> Result<Self, String> {
        let public = std::fs::read(&settings.jwt_public_key_location)
            .map_err(|e| format!("JWT public key {}: {e}", settings.jwt_public_key_location))?;
        let decoding =
            DecodingKey::from_rsa_pem(&public).map_err(|e| format!("JWT public key: {e}"))?;
        // A replica may only validate; signing then fails
        let encoding = match std::fs::read(&settings.jwt_private_key_location) {
            Ok(private) => Some(
                EncodingKey::from_rsa_pem(&private).map_err(|e| format!("JWT private key: {e}"))?,
            ),
            Err(_) => None,
        };
        Ok(Jwt {
            issuer: settings.jwt_issuer.clone(),
            audience: settings.jwt_audience.clone(),
            decoding,
            encoding,
            verified: moka::sync::Cache::builder()
                .max_capacity(VERIFIED_MAX)
                .time_to_live(std::time::Duration::from_secs(24 * 3600))
                .build(),
        })
    }

    #[allow(clippy::too_many_arguments)]
    pub fn issue(
        &self,
        user_id: Uuid,
        email: &str,
        roles: &[String],
        company_id: &str,
        membership_id: Uuid,
        session_id: Uuid,
        issued_at: DateTime<Utc>,
        expires_at: DateTime<Utc>,
    ) -> Result<String, String> {
        let key = self.encoding.as_ref().ok_or("No JWT private key")?;
        let claims = TokenClaims {
            iss: self.issuer.clone(),
            aud: self.audience.clone(),
            sub: user_id.to_string(),
            upn: email.to_string(),
            groups: roles.to_vec(),
            tid: company_id.to_string(),
            mid: membership_id.to_string(),
            sid: session_id.to_string(),
            jti: ids::new_id().to_string(),
            iat: issued_at.timestamp(),
            nbf: issued_at.timestamp(),
            exp: expires_at.timestamp(),
        };
        let mut header = Header::new(jsonwebtoken::Algorithm::RS256);
        header.typ = Some("JWT".into());
        encode(&header, &claims, key).map_err(|e| format!("JWT: {e}"))
    }

    /// The claims of a valid token, or the code of the failure (token_expired, token_invalid)
    /// The claims of a valid token. The signature (RSA, most of the cost of a request) is
    /// checked once: the same text stays valid until its expiry, so until then it is answered
    /// from the cache of verified tokens.
    pub fn validate(&self, token: &str) -> Result<Claims, &'static str> {
        let now = ids::now().timestamp();
        if let Some((claims, exp)) = self.verified.get(token) {
            if now < exp {
                return Ok(claims);
            }
            self.verified.invalidate(token);
        }
        let (claims, exp) = self.verify(token)?;
        if now < exp {
            self.verified
                .insert(token.to_string(), (claims.clone(), exp));
        }
        Ok(claims)
    }

    fn verify(&self, token: &str) -> Result<(Claims, i64), &'static str> {
        let mut validation = Validation::new(jsonwebtoken::Algorithm::RS256);
        validation.set_issuer(&[&self.issuer]);
        validation.set_audience(&[&self.audience]);
        validation.leeway = 60;
        validation.validate_nbf = true;
        validation.set_required_spec_claims(&["exp", "iss", "aud", "sub"]);
        let data = decode::<ReadClaims>(token, &self.decoding, &validation).map_err(|e| match e
            .kind()
        {
            ErrorKind::ExpiredSignature => "token_expired",
            _ => "token_invalid",
        })?;
        let claims = data.claims;
        let id = |text: &Option<String>| text.as_deref().and_then(|t| Uuid::parse_str(t).ok());
        let user_id = id(&claims.sub).ok_or("token_invalid")?;
        Ok((
            Claims {
                user_id,
                email: claims.upn,
                company_id: claims.tid,
                membership_id: id(&claims.mid),
                session_id: id(&claims.sid),
            },
            claims.exp,
        ))
    }
}

/// Argon2id password hashes (02 §5.2) as PHC strings, with the OWASP parameters:
/// $argon2id$v=19$m=19456,t=2,p=1$salt$hash. Bcrypt hashes of the first model are still
/// accepted, and needs_rehash tells signin to replace them.
pub struct Passwords;

const MEMORY_KIB: u32 = 19456;
const ITERATIONS: u32 = 2;
const PARALLELISM: u32 = 1;
const PREFIX: &str = "$argon2id$v=19$m=19456,t=2,p=1$";

// Compared against when the e-mail does not exist, so both cases take the same time
static DUMMY: OnceLock<String> = OnceLock::new();

// Each hash takes MEMORY_KIB, so at most PASSWORD_HASH_MAX_CONCURRENT run at once: a burst
// of signins (they need no credentials) waits its turn instead of exhausting the memory
static PERMITS: OnceLock<Arc<Semaphore>> = OnceLock::new();

fn permits() -> Arc<Semaphore> {
    PERMITS.get_or_init(|| Arc::new(Semaphore::new(4))).clone()
}

/// Runs a hash on the blocking threads under a permit, held until the hash ends even if the
/// request is dropped meanwhile
async fn limited<T: Send + 'static>(work: impl FnOnce() -> T + Send + 'static) -> Option<T> {
    let permit = permits().acquire_owned().await.ok()?;
    tokio::task::spawn_blocking(move || {
        let _permit = permit;
        work()
    })
    .await
    .ok()
}

// The memory of the hashes of the current parameters, reused: allocated and freed on each
// hash, the allocator kept the 19 MiB of every thread that ever hashed (one arena per
// thread). At most one per permit is kept, so the hashes take a fixed MEMORY_KIB × limit.
static BUFFERS: Mutex<Vec<Vec<Block>>> = Mutex::new(Vec::new());
static BUFFERS_KEPT: AtomicUsize = AtomicUsize::new(4);

// The kept buffers go back to the system after BUFFERS_IDLE without a hash: a burst of
// signins no longer holds MEMORY_KIB × limit for the life of the process
const BUFFERS_IDLE: Duration = Duration::from_secs(60);
const BUFFERS_CHECK: Duration = Duration::from_secs(30);
static STARTED: OnceLock<Instant> = OnceLock::new();
/// When the last hash ended, in milliseconds since STARTED
static LAST_HASH: AtomicU64 = AtomicU64::new(0);

fn now_ms() -> u64 {
    STARTED.get_or_init(Instant::now).elapsed().as_millis() as u64
}

/// Frees the kept buffers when no hash ended in the last `idle`; true when it freed any
fn release_idle_buffers(idle: Duration) -> bool {
    let freed = {
        let mut buffers = BUFFERS.lock().unwrap_or_else(|e| e.into_inner());
        if buffers.is_empty()
            || now_ms().saturating_sub(LAST_HASH.load(Ordering::Relaxed)) < idle.as_millis() as u64
        {
            return false;
        }
        std::mem::take(&mut *buffers)
    };
    drop(freed);
    true
}

/// Blocks of 4 MiB or more get a mapping of their own (glibc), so a freed buffer goes back to
/// the system at once. By default glibc raises its mmap threshold after the first large free,
/// and the next buffers land in the arenas of the hashing threads, whose pages it keeps.
fn map_large_blocks() {
    #[cfg(target_env = "gnu")]
    unsafe {
        libc::mallopt(libc::M_MMAP_THRESHOLD, 4 * 1024 * 1024);
    }
}

/// The thread that frees the buffers of an idle instance, started once
fn watch_buffers() {
    static STARTED_WATCH: OnceLock<()> = OnceLock::new();
    STARTED_WATCH.get_or_init(|| {
        now_ms();
        let _ = std::thread::Builder::new()
            .name("argon2-buffers".into())
            .spawn(|| {
                loop {
                    std::thread::sleep(BUFFERS_CHECK);
                    release_idle_buffers(BUFFERS_IDLE);
                }
            });
    });
}

fn argon2(
    password: &str,
    salt: &[u8],
    memory: u32,
    iterations: u32,
    parallelism: u32,
) -> Option<Vec<u8>> {
    let params = Params::new(memory, iterations, parallelism, Some(32)).ok()?;
    let count = params.block_count();
    let standard = memory == MEMORY_KIB && parallelism == PARALLELISM;
    let reused = if standard {
        BUFFERS.lock().unwrap_or_else(|e| e.into_inner()).pop()
    } else {
        None
    };
    // Argon2 writes every block before it reads it, so a reused buffer needs no clearing
    let mut blocks = reused.unwrap_or_else(|| vec![Block::default(); count]);
    let mut out = vec![0u8; 32];
    let hashed = Argon2::new(Algorithm::Argon2id, Version::V0x13, params)
        .hash_password_into_with_memory(password.as_bytes(), salt, &mut out, blocks.as_mut_slice())
        .is_ok();
    if standard {
        let mut buffers = BUFFERS.lock().unwrap_or_else(|e| e.into_inner());
        if buffers.len() < BUFFERS_KEPT.load(Ordering::Relaxed) {
            buffers.push(blocks);
        }
        LAST_HASH.store(now_ms(), Ordering::Relaxed);
    }
    hashed.then_some(out)
}

impl Passwords {
    /// Sets the number of hashes at once (PASSWORD_HASH_MAX_CONCURRENT); the first call wins
    pub fn limit(settings: &Settings) {
        let limit = settings.password_hash_max_concurrent;
        if PERMITS.set(Arc::new(Semaphore::new(limit))).is_ok() {
            BUFFERS_KEPT.store(limit, Ordering::Relaxed);
        }
        map_large_blocks();
        watch_buffers();
    }

    /// hash, off the async threads and under the limit
    pub async fn hash_limited(password: String) -> Option<String> {
        limited(move || Passwords::hash(&password)).await
    }

    /// matches, off the async threads and under the limit; false when it could not run
    pub async fn matches_limited(password: String, hash: String) -> bool {
        limited(move || Passwords::matches(&password, &hash))
            .await
            .unwrap_or(false)
    }

    /// match_dummy, off the async threads and under the limit
    pub async fn match_dummy_limited(password: String) {
        limited(move || Passwords::match_dummy(&password)).await;
    }

    pub fn hash(password: &str) -> String {
        let mut salt = [0u8; 16];
        rand::fill(&mut salt);
        let hash = argon2(password, &salt, MEMORY_KIB, ITERATIONS, PARALLELISM)
            .expect("argon2 parameters");
        format!(
            "{PREFIX}{}${}",
            STANDARD_NO_PAD.encode(salt),
            STANDARD_NO_PAD.encode(hash)
        )
    }

    pub fn matches(password: &str, hash: &str) -> bool {
        if hash.starts_with("$2") {
            return bcrypt::verify(password, hash).unwrap_or(false);
        }
        let parts: Vec<&str> = hash.split('$').collect();
        if parts.len() != 6 || parts[1] != "argon2id" {
            return false;
        }
        let (mut memory, mut iterations, mut parallelism) = (0, 0, 0);
        for parameter in parts[3].split(',') {
            let Some((name, value)) = parameter.split_once('=') else {
                return false;
            };
            let Ok(value) = value.parse::<u32>() else {
                return false;
            };
            match name {
                "m" => memory = value,
                "t" => iterations = value,
                "p" => parallelism = value,
                _ => return false,
            }
        }
        let decode = |text: &str| STANDARD_NO_PAD.decode(text.trim_end_matches('=')).ok();
        let (Some(salt), Some(expected)) = (decode(parts[4]), decode(parts[5])) else {
            return false;
        };
        match argon2(password, &salt, memory, iterations, parallelism) {
            Some(actual) => constant_eq(&actual, &expected),
            None => false,
        }
    }

    pub fn needs_rehash(hash: &str) -> bool {
        !hash.starts_with(PREFIX)
    }

    pub fn match_dummy(password: &str) {
        let dummy = DUMMY.get_or_init(|| Passwords::hash("dummy-password-0"));
        Passwords::matches(password, dummy);
    }

    /// Password policy (02 §5.2); empty when the password is acceptable
    pub fn policy_errors(password: Option<&str>, email: Option<&str>) -> Vec<String> {
        let mut errors = vec![];
        let length = password.map(|p| p.encode_utf16().count()).unwrap_or(0);
        if password.is_none() || length < 8 {
            errors.push("A senha deve ter ao menos 8 caracteres.".to_string());
        } else if length > 128 {
            errors.push("A senha deve ter no máximo 128 caracteres.".to_string());
        }
        if let Some(password) = password {
            if !password.chars().any(char::is_alphabetic)
                || !password.chars().any(|c| c.is_numeric())
            {
                errors.push("A senha deve ter ao menos uma letra e um número.".to_string());
            }
            if let Some(email) = email
                && password.trim().to_lowercase() == email.trim().to_lowercase()
            {
                errors.push("A senha não pode ser igual ao e-mail.".to_string());
            }
        }
        errors
    }
}

fn constant_eq(a: &[u8], b: &[u8]) -> bool {
    a.len() == b.len() && a.iter().zip(b).fold(0u8, |acc, (x, y)| acc | (x ^ y)) == 0
}

/// Opaque tokens (refresh, invitation, password reset): 32 random bytes in base64url for
/// the client, and only their SHA-256 in the database (02 §5.1)
pub mod opaque {
    use super::*;

    pub fn generate() -> String {
        let mut bytes = [0u8; 32];
        rand::fill(&mut bytes);
        URL_SAFE_NO_PAD.encode(bytes)
    }

    pub fn hash(token: &str) -> String {
        hex::encode(Sha256::digest(token.as_bytes()))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn idle_argon2_buffers_are_released() {
        let hash = Passwords::hash("Senha@2026");
        // A hash just ended: the buffers stay for the next one
        assert!(!release_idle_buffers(Duration::from_secs(3600)));
        release_idle_buffers(Duration::ZERO);
        // The hashes after the release allocate their memory again
        assert!(Passwords::matches("Senha@2026", &hash));
    }

    #[test]
    fn passwords_round_trip() {
        let hash = Passwords::hash("Senha@2026");
        assert!(hash.starts_with(PREFIX));
        assert!(Passwords::matches("Senha@2026", &hash));
        assert!(!Passwords::matches("Senha@2027", &hash));
        assert!(!Passwords::needs_rehash(&hash));
        let bcrypt = bcrypt::hash("Senha@2026", 4).unwrap();
        assert!(Passwords::matches("Senha@2026", &bcrypt));
        assert!(Passwords::needs_rehash(&bcrypt));
    }

    #[tokio::test(flavor = "multi_thread", worker_threads = 4)]
    async fn hashes_run_at_most_the_limit_at_once() {
        use std::sync::atomic::{AtomicUsize, Ordering};
        let running = Arc::new(AtomicUsize::new(0));
        let most = Arc::new(AtomicUsize::new(0));
        let tasks: Vec<_> = (0..16)
            .map(|_| {
                let (running, most) = (running.clone(), most.clone());
                tokio::spawn(limited(move || {
                    let now = running.fetch_add(1, Ordering::SeqCst) + 1;
                    most.fetch_max(now, Ordering::SeqCst);
                    std::thread::sleep(std::time::Duration::from_millis(20));
                    running.fetch_sub(1, Ordering::SeqCst);
                }))
            })
            .collect();
        for task in tasks {
            assert!(task.await.unwrap().is_some());
        }
        let limit = permits().available_permits();
        let most = most.load(Ordering::SeqCst);
        assert!(
            most <= limit,
            "{most} hashes at once, above the limit of {limit}"
        );
        assert!(most > 1, "the hashes ran one at a time");
    }

    #[test]
    fn policy() {
        assert_eq!(Passwords::policy_errors(Some("short"), None).len(), 2);
        assert!(Passwords::policy_errors(Some("Senha@2026"), Some("a@b.com")).is_empty());
        assert_eq!(
            Passwords::policy_errors(Some("a1@b.com"), Some("A1@b.com")),
            vec!["A senha não pode ser igual ao e-mail."]
        );
    }

    #[test]
    fn opaque_tokens() {
        let token = opaque::generate();
        assert_eq!(token.len(), 43);
        assert_eq!(
            opaque::hash("abc"),
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        );
    }
}
