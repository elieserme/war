//! Object storage (02 §9.1). The database keeps only the key, never a URL: URLs are made
//! per response, public when S3_PUBLIC_BASE_URL is set, presigned otherwise.

use std::collections::HashMap;
use std::sync::Mutex;
use std::time::Duration;

use async_trait::async_trait;
use rusty_s3::{Bucket, Credentials, S3Action, UrlStyle};

use super::settings::Settings;

#[async_trait]
pub trait Storage: Send + Sync {
    async fn put(
        &self,
        key: &str,
        bytes: Vec<u8>,
        content_type: &str,
        cache_control: &str,
    ) -> Result<(), String>;

    async fn delete(&self, key: &str) -> Result<(), String>;

    fn presigned_get(&self, key: &str, ttl: Duration, download_name: Option<&str>) -> String;

    /// Present when S3_PUBLIC_BASE_URL is set
    fn public_url(&self, key: &str) -> Option<String>;

    /// The bytes of the object, None when it does not exist
    async fn read(&self, key: &str) -> Result<Option<Vec<u8>>, String>;
}

#[derive(Clone, Debug)]
pub struct StoredObject {
    pub bytes: Vec<u8>,
    pub content_type: String,
    pub cache_control: String,
}

/// Storage in memory, for tests (STORAGE_BACKEND=memory); URLs point nowhere
#[derive(Default)]
pub struct MemoryStorage {
    pub objects: Mutex<HashMap<String, StoredObject>>,
}

#[async_trait]
impl Storage for MemoryStorage {
    async fn put(
        &self,
        key: &str,
        bytes: Vec<u8>,
        content_type: &str,
        cache_control: &str,
    ) -> Result<(), String> {
        let object = StoredObject {
            bytes,
            content_type: content_type.into(),
            cache_control: cache_control.into(),
        };
        self.objects
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .insert(key.to_string(), object);
        Ok(())
    }

    async fn delete(&self, key: &str) -> Result<(), String> {
        self.objects
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .remove(key);
        Ok(())
    }

    fn presigned_get(&self, key: &str, ttl: Duration, _: Option<&str>) -> String {
        format!("memory://{key}?ttl={}", ttl.as_secs())
    }

    fn public_url(&self, _: &str) -> Option<String> {
        None
    }

    async fn read(&self, key: &str) -> Result<Option<Vec<u8>>, String> {
        Ok(self
            .objects
            .lock()
            .unwrap_or_else(|e| e.into_inner())
            .get(key)
            .map(|o| o.bytes.clone()))
    }
}

/// Storage on any S3 compatible service (RustFS, MinIO, Cloudflare R2, AWS S3). Every
/// request is a presigned URL with UNSIGNED-PAYLOAD and a plain body, which all of them take
/// (no chunked encoding nor checksum trailers).
pub struct S3Storage {
    bucket: Bucket,
    credentials: Option<Credentials>,
    public_base_url: Option<String>,
    http: reqwest::Client,
}

const SIGN_TTL: Duration = Duration::from_secs(300);

impl S3Storage {
    pub fn new(settings: &Settings) -> Result<Self, String> {
        let endpoint = settings
            .s3_endpoint
            .parse()
            .map_err(|e| format!("S3_ENDPOINT: {e}"))?;
        let style = if settings.s3_force_path_style {
            UrlStyle::Path
        } else {
            UrlStyle::VirtualHost
        };
        let bucket = Bucket::new(
            endpoint,
            style,
            settings.s3_bucket.clone(),
            settings.s3_region.clone(),
        )
        .map_err(|e| format!("S3 bucket: {e}"))?;
        let credentials = match (&settings.s3_access_key_id, &settings.s3_secret_access_key) {
            (Some(id), Some(secret)) => Some(Credentials::new(id.clone(), secret.clone())),
            _ => None,
        };
        let http = reqwest::Client::builder()
            .timeout(Duration::from_secs(60))
            .build()
            .map_err(|e| e.to_string())?;
        Ok(S3Storage {
            bucket,
            credentials,
            public_base_url: settings.s3_public_base_url.clone(),
            http,
        })
    }
}

async fn check(
    response: Result<reqwest::Response, reqwest::Error>,
    what: &str,
) -> Result<reqwest::Response, String> {
    let response = response.map_err(|e| format!("S3 {what}: {e}"))?;
    if response.status().is_success() || response.status().as_u16() == 404 {
        return Ok(response);
    }
    let status = response.status();
    let body = response.text().await.unwrap_or_default();
    Err(format!(
        "S3 {what}: {status} {}",
        body.chars().take(500).collect::<String>()
    ))
}

#[async_trait]
impl Storage for S3Storage {
    async fn put(
        &self,
        key: &str,
        bytes: Vec<u8>,
        content_type: &str,
        cache_control: &str,
    ) -> Result<(), String> {
        let url = self
            .bucket
            .put_object(self.credentials.as_ref(), key)
            .sign(SIGN_TTL);
        let response = self
            .http
            .put(url)
            .header("content-type", content_type)
            .header("cache-control", cache_control)
            .header("content-length", bytes.len())
            .body(bytes)
            .send()
            .await;
        let response = check(response, "put").await?;
        if response.status().as_u16() == 404 {
            return Err(format!("S3 put {key}: bucket not found"));
        }
        Ok(())
    }

    async fn delete(&self, key: &str) -> Result<(), String> {
        let url = self
            .bucket
            .delete_object(self.credentials.as_ref(), key)
            .sign(SIGN_TTL);
        check(self.http.delete(url).send().await, "delete")
            .await
            .map(|_| ())
    }

    fn presigned_get(&self, key: &str, ttl: Duration, download_name: Option<&str>) -> String {
        let mut action = self.bucket.get_object(self.credentials.as_ref(), key);
        if let Some(name) = download_name {
            action.query_mut().insert(
                "response-content-disposition",
                format!("attachment; filename=\"{name}\""),
            );
        }
        action.sign(ttl).to_string()
    }

    fn public_url(&self, key: &str) -> Option<String> {
        self.public_base_url
            .as_ref()
            .map(|base| format!("{base}/{key}"))
    }

    async fn read(&self, key: &str) -> Result<Option<Vec<u8>>, String> {
        let url = self
            .bucket
            .get_object(self.credentials.as_ref(), key)
            .sign(SIGN_TTL);
        let response = check(self.http.get(url).send().await, "get").await?;
        if response.status().as_u16() == 404 {
            return Ok(None);
        }
        Ok(Some(
            response
                .bytes()
                .await
                .map_err(|e| format!("S3 get: {e}"))?
                .to_vec(),
        ))
    }
}
