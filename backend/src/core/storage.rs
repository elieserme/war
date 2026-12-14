use std::collections::HashMap;
use std::io::Cursor;
use std::sync::{Arc, Mutex};
use std::time::Duration;

use anyhow::{Context, Result, anyhow};
use chrono::Utc;
use hmac::{Hmac, Mac};
use image::ImageFormat;
use reqwest::Client;
use sha2::{Digest, Sha256};
use tokio::sync::Semaphore;

use crate::core::{config::Settings, error::{AppError, AppResult}, ids::new_id};

const CACHE_CONTROL_IMMUTABLE: &str = "public, max-age=31536000, immutable";
const MAX_INPUT_SIDE: u32 = 8000;
const MAX_SIDE: u32 = 1600;
const THUMB_SIDE: u32 = 320;

/// S3-compatible object storage abstraction supporting RustFS/S3 and in-memory tests.
pub enum Storage {
    Memory(MemoryStorage),
    S3(S3Storage),
}

impl Storage {
    pub async fn from_settings(s: &Settings) -> Result<Self> {
        if s.storage_backend.eq_ignore_ascii_case("memory") {
            return Ok(Self::Memory(MemoryStorage::default()));
        }
        let s3 = S3Storage::new(s)?;
        if s.s3_auto_create_bucket {
            if let Err(err) = s3.ensure_bucket().await {
                tracing::warn!(error = %err, bucket = %s.s3_bucket, "could not auto-create RustFS/S3 bucket (will continue)");
            }
        }
        Ok(Self::S3(s3))
    }

    pub async fn put(&self, key: &str, data: Vec<u8>, content_type: &str, cache_control: &str) -> Result<()> {
        match self {
            Self::Memory(m) => {
                m.objects.lock().unwrap().insert(key.to_string(), data);
                Ok(())
            }
            Self::S3(s3) => s3.put(key, data, content_type, cache_control).await,
        }
    }

    pub async fn get(&self, key: &str) -> Result<Option<Vec<u8>>> {
        match self {
            Self::Memory(m) => Ok(m.objects.lock().unwrap().get(key).cloned()),
            Self::S3(s3) => s3.get(key).await,
        }
    }

    pub async fn delete(&self, key: &str) -> Result<()> {
        match self {
            Self::Memory(m) => {
                m.objects.lock().unwrap().remove(key);
                Ok(())
            }
            Self::S3(s3) => s3.delete(key).await,
        }
    }

    pub async fn delete_prefix(&self, prefix: &str) -> Result<usize> {
        match self {
            Self::Memory(m) => {
                let mut map = m.objects.lock().unwrap();
                let before = map.len();
                map.retain(|k, _| !k.starts_with(prefix));
                Ok(before - map.len())
            }
            Self::S3(s3) => s3.delete_prefix(prefix).await,
        }
    }

    pub async fn ping(&self) -> Result<()> {
        match self {
            Self::Memory(_) => Ok(()),
            Self::S3(s3) => s3.ping().await,
        }
    }

    pub fn public_url(&self, key: &str) -> Option<String> {
        match self {
            Self::Memory(_) => None,
            Self::S3(s3) => {
                if s3.public_base.is_empty() {
                    None
                } else {
                    Some(format!("{}/{}", s3.public_base, key))
                }
            }
        }
    }

    pub fn presigned_get(&self, key: &str, ttl: Duration) -> String {
        match self {
            Self::Memory(_) => format!("memory://{key}?ttl={}", ttl.as_secs()),
            Self::S3(s3) => s3.presigned_get(key, ttl),
        }
    }
}

#[derive(Default)]
pub struct MemoryStorage {
    pub objects: Mutex<HashMap<String, Vec<u8>>>,
}

/// Lightweight AWS SigV4 S3 client tailored for RustFS (path-style & virtual-host-style).
pub struct S3Storage {
    client: Client,
    endpoint: String,
    host: String,
    bucket: String,
    region: String,
    access_key: String,
    secret_key: String,
    force_path_style: bool,
    public_base: String,
}

impl S3Storage {
    pub fn new(s: &Settings) -> Result<Self> {
        let endpoint = s.s3_endpoint.trim_end_matches('/').to_string();
        let parsed = reqwest::Url::parse(&endpoint).context("invalid S3_ENDPOINT")?;
        let host = match parsed.port() {
            Some(port) => format!("{}:{port}", parsed.host_str().unwrap_or("localhost")),
            None => parsed.host_str().unwrap_or("localhost").to_string(),
        };
        let client = Client::builder()
            .timeout(Duration::from_secs(30))
            .build()
            .context("build S3 HTTP client")?;
        Ok(Self {
            client,
            endpoint,
            host,
            bucket: s.s3_bucket.clone(),
            region: s.s3_region.clone(),
            access_key: s.s3_access_key_id.clone(),
            secret_key: s.s3_secret_access_key.clone(),
            force_path_style: s.s3_force_path_style,
            public_base: s.s3_public_base_url.clone(),
        })
    }

    fn object_path(&self, key: &str) -> String {
        let encoded_key: String = key
            .split('/')
            .map(|seg| urlencoding::encode(seg).into_owned())
            .collect::<Vec<_>>()
            .join("/");
        if self.force_path_style {
            format!("/{}/{}", self.bucket, encoded_key)
        } else {
            format!("/{encoded_key}")
        }
    }

    fn object_host(&self) -> String {
        if self.force_path_style {
            self.host.clone()
        } else {
            format!("{}.{}", self.bucket, self.host)
        }
    }

    fn object_url(&self, path: &str) -> String {
        if self.force_path_style {
            format!("{}{}", self.endpoint, path)
        } else {
            let scheme = self.endpoint.split("://").next().unwrap_or("http");
            format!("{scheme}://{}{path}", self.object_host())
        }
    }

    async fn ping(&self) -> Result<()> {
        let path = format!("/{}", self.bucket);
        let resp = self
            .signed_request("HEAD", &self.host, &path, "", &[], &[])
            .await?;
        if resp.status().is_success() {
            Ok(())
        } else {
            Err(anyhow!("S3 HEAD {}: {}", self.bucket, resp.status()))
        }
    }

    async fn ensure_bucket(&self) -> Result<()> {
        let path = format!("/{}", self.bucket);
        let url = format!("{}{}", self.endpoint, path);
        let resp = self.signed_request("HEAD", &self.host, &path, "", &[], &[]).await?;
        if resp.status().is_success() {
            return Ok(());
        }
        let create = self.signed_request("PUT", &self.host, &path, "", &[], &[]).await?;
        if create.status().is_success() || create.status().as_u16() == 409 {
            tracing::info!(bucket = %self.bucket, url = %url, "ensured RustFS/S3 bucket");
            Ok(())
        } else {
            let status = create.status();
            let text = create.text().await.unwrap_or_default();
            Err(anyhow!("create bucket {}: {} {}", self.bucket, status, text))
        }
    }

    async fn put(&self, key: &str, data: Vec<u8>, content_type: &str, cache_control: &str) -> Result<()> {
        let path = self.object_path(key);
        let host = self.object_host();
        let extra = [
            ("content-type", content_type),
            ("cache-control", cache_control),
        ];
        let resp = self.signed_request("PUT", &host, &path, "", &extra, &data).await?;
        if !resp.status().is_success() {
            let status = resp.status();
            let text = resp.text().await.unwrap_or_default();
            return Err(anyhow!("S3 PUT {key}: {status} {text}"));
        }
        Ok(())
    }

    async fn get(&self, key: &str) -> Result<Option<Vec<u8>>> {
        let path = self.object_path(key);
        let host = self.object_host();
        let resp = self.signed_request("GET", &host, &path, "", &[], &[]).await?;
        if resp.status().as_u16() == 404 {
            return Ok(None);
        }
        if !resp.status().is_success() {
            return Err(anyhow!("S3 GET {key}: {}", resp.status()));
        }
        Ok(Some(resp.bytes().await?.to_vec()))
    }

    async fn delete(&self, key: &str) -> Result<()> {
        let path = self.object_path(key);
        let host = self.object_host();
        let resp = self.signed_request("DELETE", &host, &path, "", &[], &[]).await?;
        if !resp.status().is_success() && resp.status().as_u16() != 404 {
            return Err(anyhow!("S3 DELETE {key}: {}", resp.status()));
        }
        Ok(())
    }

    async fn delete_prefix(&self, prefix: &str) -> Result<usize> {
        let mut deleted = 0usize;
        let mut token: Option<String> = None;
        let path = if self.force_path_style {
            format!("/{}", self.bucket)
        } else {
            "/".to_string()
        };
        let host = self.object_host();

        loop {
            let mut params: Vec<(&str, String)> = vec![
                ("list-type", "2".to_string()),
                ("prefix", urlencoding::encode(prefix).into_owned()),
            ];
            if let Some(ref t) = token {
                params.push(("continuation-token", urlencoding::encode(t).into_owned()));
            }
            params.sort_by(|a, b| a.0.cmp(b.0));
            let query: String = params
                .iter()
                .map(|(k, v)| format!("{k}={v}"))
                .collect::<Vec<_>>()
                .join("&");

            let resp = self.signed_request("GET", &host, &path, &query, &[], &[]).await?;
            if resp.status().as_u16() == 404 {
                break;
            }
            if !resp.status().is_success() {
                return Err(anyhow!("S3 LIST prefix={prefix}: {}", resp.status()));
            }
            let xml = resp.text().await?;
            let keys = extract_xml_tags(&xml, "Key");
            for key in keys {
                self.delete(&key).await?;
                deleted += 1;
            }
            token = extract_xml_tags(&xml, "NextContinuationToken").into_iter().next();
            if token.is_none() {
                break;
            }
        }
        Ok(deleted)
    }

    async fn signed_request(
        &self,
        method: &str,
        host: &str,
        canonical_uri: &str,
        canonical_query: &str,
        extra_headers: &[(&str, &str)],
        body: &[u8],
    ) -> Result<reqwest::Response> {
        let now = Utc::now();
        let amz_date = now.format("%Y%m%dT%H%M%SZ").to_string();
        let date_stamp = now.format("%Y%m%d").to_string();
        let payload_hash = hex::encode(Sha256::digest(body));

        let mut headers_list: Vec<(String, String)> = vec![
            ("host".into(), host.to_string()),
            ("x-amz-content-sha256".into(), payload_hash.clone()),
            ("x-amz-date".into(), amz_date.clone()),
        ];
        for (k, v) in extra_headers {
            headers_list.push((k.to_ascii_lowercase(), v.trim().to_string()));
        }
        headers_list.sort_by(|a, b| a.0.cmp(&b.0));

        let canonical_headers: String = headers_list
            .iter()
            .map(|(k, v)| format!("{k}:{v}\n"))
            .collect();
        let signed_headers: String = headers_list
            .iter()
            .map(|(k, _)| k.as_str())
            .collect::<Vec<_>>()
            .join(";");

        let canonical_request = format!(
            "{method}\n{canonical_uri}\n{canonical_query}\n{canonical_headers}\n{signed_headers}\n{payload_hash}"
        );
        let credential_scope = format!("{date_stamp}/{}/s3/aws4_request", self.region);
        let string_to_sign = format!(
            "AWS4-HMAC-SHA256\n{amz_date}\n{credential_scope}\n{}",
            hex::encode(Sha256::digest(canonical_request.as_bytes()))
        );
        let signature = hex::encode(sigv4_sign(&self.secret_key, &date_stamp, &self.region, &string_to_sign));
        let auth_header = format!(
            "AWS4-HMAC-SHA256 Credential={}/{credential_scope}, SignedHeaders={signed_headers}, Signature={signature}",
            self.access_key
        );

        let url = if canonical_query.is_empty() {
            self.object_url(canonical_uri)
        } else {
            format!("{}?{canonical_query}", self.object_url(canonical_uri))
        };

        let mut req = self.client.request(method.parse()?, &url);
        req = req
            .header("x-amz-date", &amz_date)
            .header("x-amz-content-sha256", &payload_hash)
            .header("authorization", auth_header);
        for (k, v) in extra_headers {
            req = req.header(*k, *v);
        }
        if !body.is_empty() {
            req = req.body(body.to_vec());
        }
        Ok(req.send().await?)
    }

    /// Generates an AWS SigV4 presigned GET URL valid for `ttl`.
    pub fn presigned_get(&self, key: &str, ttl: Duration) -> String {
        let now = Utc::now();
        let amz_date = now.format("%Y%m%dT%H%M%SZ").to_string();
        let date_stamp = now.format("%Y%m%d").to_string();
        let path = self.object_path(key);
        let host = self.object_host();
        let credential_scope = format!("{date_stamp}/{}/s3/aws4_request", self.region);
        let credential = format!("{}/{credential_scope}", self.access_key);

        let mut params = vec![
            ("X-Amz-Algorithm", "AWS4-HMAC-SHA256".to_string()),
            ("X-Amz-Credential", urlencoding::encode(&credential).into_owned()),
            ("X-Amz-Date", amz_date.clone()),
            ("X-Amz-Expires", ttl.as_secs().clamp(1, 604_800).to_string()),
            ("X-Amz-SignedHeaders", "host".to_string()),
        ];
        params.sort_by(|a, b| a.0.cmp(b.0));
        let canonical_query: String = params
            .iter()
            .map(|(k, v)| format!("{k}={v}"))
            .collect::<Vec<_>>()
            .join("&");
        let canonical_request = format!("GET\n{path}\n{canonical_query}\nhost:{host}\n\nhost\nUNSIGNED-PAYLOAD");
        let string_to_sign = format!(
            "AWS4-HMAC-SHA256\n{amz_date}\n{credential_scope}\n{}",
            hex::encode(Sha256::digest(canonical_request.as_bytes()))
        );
        let signature = hex::encode(sigv4_sign(&self.secret_key, &date_stamp, &self.region, &string_to_sign));
        format!("{}?{canonical_query}&X-Amz-Signature={signature}", self.object_url(&path))
    }
}

fn extract_xml_tags(xml: &str, tag: &str) -> Vec<String> {
    let open = format!("<{tag}>");
    let close = format!("</{tag}>");
    let mut out = Vec::new();
    let mut rest = xml;
    while let Some(start) = rest.find(&open) {
        let after = &rest[start + open.len()..];
        let Some(end) = after.find(&close) else {
            break;
        };
        let raw = &after[..end];
        let decoded = raw
            .replace("&amp;", "&")
            .replace("&lt;", "<")
            .replace("&gt;", ">")
            .replace("&quot;", "\"")
            .replace("&apos;", "'");
        out.push(decoded);
        rest = &after[end + close.len()..];
    }
    out
}

fn hmac_sha256(key: &[u8], data: &[u8]) -> Vec<u8> {
    type HmacSha256 = Hmac<Sha256>;
    let mut mac = HmacSha256::new_from_slice(key).expect("hmac key");
    mac.update(data);
    mac.finalize().into_bytes().to_vec()
}

fn sigv4_sign(secret: &str, date_stamp: &str, region: &str, string_to_sign: &str) -> Vec<u8> {
    let k_date = hmac_sha256(format!("AWS4{secret}").as_bytes(), date_stamp.as_bytes());
    let k_region = hmac_sha256(&k_date, region.as_bytes());
    let k_service = hmac_sha256(&k_region, b"s3");
    let k_signing = hmac_sha256(&k_service, b"aws4_request");
    hmac_sha256(&k_signing, string_to_sign.as_bytes())
}

pub fn thumbnail_key(key: &str) -> String {
    match key.rfind('.') {
        Some(idx) => format!("{}_thumb{}", &key[..idx], &key[idx..]),
        None => format!("{key}_thumb"),
    }
}

pub fn is_supported_image(bytes: &[u8]) -> bool {
    let is_jpeg = bytes.len() >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF;
    let is_png = bytes.starts_with(&[0x89, b'P', b'N', b'G', 13, 10, 0x1A, 10]);
    let is_webp = bytes.len() >= 12 && &bytes[0..4] == b"RIFF" && &bytes[8..12] == b"WEBP";
    is_jpeg || is_png || is_webp
}

pub struct ProcessedImage {
    pub image: Vec<u8>,
    pub thumbnail: Vec<u8>,
    pub content_type: &'static str,
    pub extension: &'static str,
}

pub struct UploadedImageInfo {
    pub key: String,
    pub thumb_key: String,
    pub content_type: &'static str,
    pub size_bytes: usize,
    pub checksum_sha256: String,
}

/// Image normalization & storage facade (max 1600px + 320px thumbnail, strips EXIF).
pub struct Images {
    pub storage: Arc<Storage>,
    permits: Arc<Semaphore>,
    max_upload_bytes: usize,
    presign_ttl: Duration,
}

impl Images {
    pub fn new(storage: Arc<Storage>, s: &Settings) -> Self {
        Self {
            storage,
            permits: Arc::new(Semaphore::new(s.image_max_concurrent.max(1))),
            max_upload_bytes: s.max_upload_bytes,
            presign_ttl: Duration::from_secs(s.s3_presign_ttl_seconds),
        }
    }

    pub fn check_size(&self, size: usize) -> AppResult<()> {
        if size > self.max_upload_bytes {
            return Err(AppError::payload_too_large(format!(
                "O arquivo pode ter no máximo {} MB.",
                self.max_upload_bytes / (1024 * 1024)
            )));
        }
        Ok(())
    }

    pub fn presigned(&self, key: &str) -> String {
        self.storage.presigned_get(key, self.presign_ttl)
    }

    pub fn url(&self, key: Option<&str>) -> Option<String> {
        let k = key?;
        Some(
            self.storage
                .public_url(k)
                .unwrap_or_else(|| self.storage.presigned_get(k, self.presign_ttl)),
        )
    }

    pub fn thumbnail_url(&self, key: Option<&str>) -> Option<String> {
        let k = key?;
        let thumb = thumbnail_key(k);
        self.url(Some(&thumb))
    }

    pub async fn upload_image(&self, prefix: &str, data: Vec<u8>) -> AppResult<String> {
        let info = self.upload_image_detailed(prefix, data).await?;
        Ok(info.key)
    }

    pub async fn upload_image_detailed(&self, prefix: &str, data: Vec<u8>) -> AppResult<UploadedImageInfo> {
        self.check_size(data.len())?;
        if !is_supported_image(&data) {
            return Err(AppError::unsupported_media_type(
                "Envie uma imagem JPEG, PNG ou WebP.",
            ));
        }
        let _permit = self
            .permits
            .acquire()
            .await
            .map_err(|_| AppError::unavailable("Processamento de imagens indisponível."))?;
        let processed = tokio::task::spawn_blocking(move || process_image_sync(&data))
            .await
            .map_err(|e| AppError::Internal(anyhow!("image task panic: {e}")))??;

        let size_bytes = processed.image.len();
        let checksum_sha256 = hex::encode(Sha256::digest(&processed.image));
        let key = format!("{}/{}.{}", prefix, new_id(), processed.extension);
        let thumb_key = thumbnail_key(&key);
        self.storage
            .put(&key, processed.image, processed.content_type, CACHE_CONTROL_IMMUTABLE)
            .await
            .map_err(AppError::Internal)?;
        if let Err(err) = self
            .storage
            .put(
                &thumb_key,
                processed.thumbnail,
                processed.content_type,
                CACHE_CONTROL_IMMUTABLE,
            )
            .await
        {
            let _ = self.storage.delete(&key).await;
            return Err(AppError::Internal(err));
        }
        Ok(UploadedImageInfo {
            key,
            thumb_key,
            content_type: processed.content_type,
            size_bytes,
            checksum_sha256,
        })
    }

    pub async fn upload_raw_object(
        &self,
        key: &str,
        data: Vec<u8>,
        content_type: &str,
    ) -> AppResult<(usize, String)> {
        self.check_size(data.len())?;
        let size_bytes = data.len();
        let checksum_sha256 = hex::encode(Sha256::digest(&data));
        self.storage
            .put(key, data, content_type, CACHE_CONTROL_IMMUTABLE)
            .await
            .map_err(AppError::Internal)?;
        Ok((size_bytes, checksum_sha256))
    }

    pub async fn delete_single(&self, key: &str) {
        if let Err(err) = self.storage.delete(key).await {
            tracing::warn!(key = %key, error = %err, "could not delete object from storage");
        }
    }

    pub async fn delete(&self, key: &str) {
        for each in [key.to_string(), thumbnail_key(key)] {
            if let Err(err) = self.storage.delete(&each).await {
                tracing::warn!(key = %each, error = %err, "could not delete object from storage");
            }
        }
    }
}

/// Extracts the first uploaded file from an Axum `Multipart` form (preferring field `"file"`).
pub async fn read_multipart_file(multipart: axum::extract::Multipart) -> AppResult<(Vec<u8>, Option<String>)> {
    let (bytes, filename, _) = read_multipart_with_fields(multipart).await?;
    Ok((bytes, filename))
}

/// Extracts the uploaded file AND any text fields from an Axum `Multipart` form.
pub async fn read_multipart_with_fields(
    mut multipart: axum::extract::Multipart,
) -> AppResult<(Vec<u8>, Option<String>, HashMap<String, String>)> {
    let mut file_entry: Option<(Vec<u8>, Option<String>)> = None;
    let mut fallback: Option<(Vec<u8>, Option<String>)> = None;
    let mut fields: HashMap<String, String> = HashMap::new();

    while let Some(field) = multipart
        .next_field()
        .await
        .map_err(|_| AppError::bad_request("Upload multipart inválido."))?
    {
        let name = field.name().map(ToOwned::to_owned);
        let file_name = field.file_name().map(ToOwned::to_owned);
        let is_file_field = name.as_deref() == Some("file") || file_name.is_some();
        if is_file_field {
            let bytes = field
                .bytes()
                .await
                .map_err(|_| AppError::bad_request("Não foi possível ler o arquivo enviado."))?
                .to_vec();
            if name.as_deref() == Some("file") {
                file_entry = Some((bytes, file_name));
            } else if fallback.is_none() {
                fallback = Some((bytes, file_name));
            }
        } else if let Some(k) = name {
            if let Ok(text) = field.text().await {
                fields.insert(k, text);
            }
        }
    }
    let (bytes, fname) = file_entry
        .or(fallback)
        .ok_or_else(|| AppError::invalid("file", "Envie um arquivo."))?;
    Ok((bytes, fname, fields))
}

fn process_image_sync(data: &[u8]) -> AppResult<ProcessedImage> {
    let img = image::load_from_memory(data)
        .map_err(|_| AppError::invalid("file", "Imagem inválida ou corrompida."))?;
    if img.width() > MAX_INPUT_SIDE || img.height() > MAX_INPUT_SIDE {
        return Err(AppError::invalid(
            "file",
            "A imagem pode ter no máximo 8000×8000 pixels.",
        ));
    }
    let has_alpha = img.color().has_alpha()
        && img.to_rgba8().pixels().any(|p| p.0[3] < 255);
    let main_img = if img.width().max(img.height()) > MAX_SIDE {
        img.thumbnail(MAX_SIDE, MAX_SIDE)
    } else {
        img
    };
    let thumb_img = main_img.thumbnail(THUMB_SIDE, THUMB_SIDE);

    let encode = |pic: &image::DynamicImage| -> AppResult<Vec<u8>> {
        let mut buf = Cursor::new(Vec::new());
        if has_alpha {
            pic.write_to(&mut buf, ImageFormat::Png)
                .map_err(|_| AppError::invalid("file", "Imagem inválida ou corrompida."))?;
        } else {
            let rgb = pic.to_rgb8();
            let mut enc = image::codecs::jpeg::JpegEncoder::new_with_quality(&mut buf, 82);
            enc.encode_image(&rgb)
                .map_err(|_| AppError::invalid("file", "Imagem inválida ou corrompida."))?;
        }
        Ok(buf.into_inner())
    };

    Ok(ProcessedImage {
        image: encode(&main_img)?,
        thumbnail: encode(&thumb_img)?,
        content_type: if has_alpha { "image/png" } else { "image/jpeg" },
        extension: if has_alpha { "png" } else { "jpg" },
    })
}
