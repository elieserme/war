//! The images (02 §9): each upload is checked and normalized (JPEG, PNG or WebP by content, at
//! most 8000×8000, turned by the EXIF orientation, without metadata, at most 1600 px on the
//! longest side plus a 320 px thumbnail, as JPEG of quality 82 or PNG when it has
//! transparency) and kept in the storage by key: an S3 compatible service (RustFS, MinIO, R2,
//! AWS), whose requests `rusty-s3` signs and `reqwest` sends, or the memory (the tests). At
//! most IMAGE_MAX_CONCURRENT are processed at once, off the async threads.

use std::collections::HashMap;
use std::io::Cursor;
use std::sync::{Arc, Mutex};
use std::time::Duration;

use image::codecs::jpeg::JpegEncoder;
use image::codecs::png::PngEncoder;
use image::{DynamicImage, ImageDecoder, ImageFormat, ImageReader, imageops::FilterType};
use rusty_s3::{Bucket, Credentials, S3Action, UrlStyle};
use tokio::sync::Semaphore;

use crate::error::{Error, Result};

const CACHE_CONTROL: &str = "public, max-age=31536000, immutable";
const MAX_INPUT_SIDE: u32 = 8000;
const MAX_SIDE: u32 = 1600;
const THUMB_SIDE: u32 = 320;
const JPEG_QUALITY: u8 = 82;
const SIGN_TTL: Duration = Duration::from_secs(60);

/// Where the files are kept
#[derive(Clone)]
pub enum Storage {
    Memory(Arc<Mutex<HashMap<String, Vec<u8>>>>),
    S3 { bucket: Arc<Bucket>, credentials: Option<Arc<Credentials>>, http: reqwest::Client, public_base: Option<String> },
}

/// What the storage is set up with (S3_* of the settings)
pub struct S3Settings {
    pub endpoint: String,
    pub bucket: String,
    pub region: String,
    pub access_key_id: String,
    pub secret_access_key: String,
    pub force_path_style: bool,
    pub public_base_url: String,
}

impl Storage {
    pub fn memory() -> Self {
        Storage::Memory(Arc::default())
    }

    pub fn s3(s: &S3Settings) -> std::result::Result<Self, String> {
        let endpoint = url::Url::parse(&s.endpoint).map_err(|e| format!("S3_ENDPOINT {:?}: {e}", s.endpoint))?;
        let style = if s.force_path_style { UrlStyle::Path } else { UrlStyle::VirtualHost };
        let bucket = Bucket::new(endpoint, style, s.bucket.clone(), s.region.clone()).map_err(|e| format!("S3: {e}"))?;
        let credentials = (!s.access_key_id.is_empty() && !s.secret_access_key.is_empty())
            .then(|| Arc::new(Credentials::new(s.access_key_id.clone(), s.secret_access_key.clone())));
        let public = s.public_base_url.trim_end_matches('/');
        Ok(Storage::S3 {
            bucket: Arc::new(bucket),
            credentials,
            http: reqwest::Client::new(),
            public_base: (!public.is_empty()).then(|| public.to_string()),
        })
    }

    async fn send(request: reqwest::RequestBuilder) -> Result<reqwest::Response> {
        let response = request.send().await.map_err(|e| Error::Internal(format!("storage: {e}")))?;
        if !response.status().is_success() && response.status() != reqwest::StatusCode::NOT_FOUND {
            return Err(Error::Internal(format!("storage: {}", response.status())));
        }
        Ok(response)
    }

    pub async fn put(&self, key: &str, data: Vec<u8>, content_type: &str) -> Result<()> {
        match self {
            Storage::Memory(m) => {
                m.lock().expect("storage").insert(key.to_string(), data);
                Ok(())
            }
            Storage::S3 { bucket, credentials, http, .. } => {
                let url = bucket.put_object(credentials.as_deref(), key).sign(SIGN_TTL);
                Self::send(http.put(url).header("content-type", content_type).header("cache-control", CACHE_CONTROL).body(data)).await?;
                Ok(())
            }
        }
    }

    pub async fn delete(&self, key: &str) -> Result<()> {
        match self {
            Storage::Memory(m) => {
                m.lock().expect("storage").remove(key);
                Ok(())
            }
            Storage::S3 { bucket, credentials, http, .. } => {
                let url = bucket.delete_object(credentials.as_deref(), key).sign(SIGN_TTL);
                Self::send(http.delete(url)).await?;
                Ok(())
            }
        }
    }

    pub async fn read(&self, key: &str) -> Result<Option<Vec<u8>>> {
        match self {
            Storage::Memory(m) => Ok(m.lock().expect("storage").get(key).cloned()),
            Storage::S3 { bucket, credentials, http, .. } => {
                let url = bucket.get_object(credentials.as_deref(), key).sign(SIGN_TTL);
                let response = Self::send(http.get(url)).await?;
                if response.status() == reqwest::StatusCode::NOT_FOUND {
                    return Ok(None);
                }
                Ok(Some(response.bytes().await.map_err(|e| Error::Internal(format!("storage: {e}")))?.to_vec()))
            }
        }
    }

    /// Deletes every file under the prefix (the files of a deleted company); answers how many
    pub async fn delete_prefix(&self, prefix: &str) -> Result<usize> {
        let keys: Vec<String> = match self {
            Storage::Memory(m) => m.lock().expect("storage").keys().filter(|k| k.starts_with(prefix)).cloned().collect(),
            Storage::S3 { bucket, credentials, http, .. } => {
                let mut keys = Vec::new();
                let mut token: Option<String> = None;
                loop {
                    let mut action = bucket.list_objects_v2(credentials.as_deref());
                    action.with_prefix(prefix);
                    if let Some(t) = &token {
                        action.with_continuation_token(t.clone());
                    }
                    let response = Self::send(http.get(action.sign(SIGN_TTL))).await?;
                    let text = response.text().await.map_err(|e| Error::Internal(format!("storage: {e}")))?;
                    let page = rusty_s3::actions::ListObjectsV2::parse_response(&text).map_err(|e| Error::Internal(format!("storage: {e}")))?;
                    keys.extend(page.contents.into_iter().map(|c| c.key));
                    match page.next_continuation_token {
                        Some(t) => token = Some(t),
                        None => break,
                    }
                }
                keys
            }
        };
        for key in &keys {
            self.delete(key).await?;
        }
        Ok(keys.len())
    }

    /// The URL of a key: under S3_PUBLIC_BASE_URL when set, else presigned for the TTL
    pub fn url(&self, key: &str, ttl: Duration) -> String {
        match self {
            Storage::Memory(_) => format!("memory://{key}?ttl={}", ttl.as_secs()),
            Storage::S3 { public_base: Some(base), .. } => format!("{base}/{key}"),
            Storage::S3 { bucket, credentials, .. } => bucket.get_object(credentials.as_deref(), key).sign(ttl).to_string(),
        }
    }
}

pub struct Processed {
    pub image: Vec<u8>,
    pub thumbnail: Vec<u8>,
    pub content_type: &'static str,
    pub extension: &'static str,
}

fn invalid() -> Error {
    Error::invalid("file", "Imagem inválida ou corrompida.")
}

fn format_of(b: &[u8]) -> Option<ImageFormat> {
    if b.starts_with(&[0xFF, 0xD8, 0xFF]) {
        Some(ImageFormat::Jpeg)
    } else if b.starts_with(&[0x89, b'P', b'N', b'G', 13, 10, 0x1A, 10]) {
        Some(ImageFormat::Png)
    } else if b.len() >= 12 && &b[0..4] == b"RIFF" && &b[8..12] == b"WEBP" {
        Some(ImageFormat::WebP)
    } else {
        None
    }
}

fn scale(img: &DynamicImage, side: u32) -> DynamicImage {
    let (w, h) = (img.width(), img.height());
    let longest = w.max(h);
    if longest <= side {
        return img.clone();
    }
    let ratio = side as f64 / longest as f64;
    let size = |n: u32| ((n as f64 * ratio).round() as u32).max(1);
    img.resize_exact(size(w), size(h), FilterType::Lanczos3)
}

/// Normalizes an uploaded image (02 §9.3)
pub fn process(data: &[u8]) -> Result<Processed> {
    let format = format_of(data)
        .ok_or_else(|| Error::Status(415, "unsupported_media_type", "Tipo de arquivo não suportado", "Envie uma imagem JPEG, PNG ou WebP.".into()))?;
    let (w, h) = ImageReader::with_format(Cursor::new(data), format).into_dimensions().map_err(|_| invalid())?;
    if w > MAX_INPUT_SIDE || h > MAX_INPUT_SIDE {
        return Err(Error::invalid("file", "A imagem pode ter no máximo 8000×8000 pixels."));
    }
    let mut decoder = ImageReader::with_format(Cursor::new(data), format).into_decoder().map_err(|_| invalid())?;
    let orientation = decoder.orientation().map_err(|_| invalid())?;
    let mut source = DynamicImage::from_decoder(decoder).map_err(|_| invalid())?;
    source.apply_orientation(orientation);
    let alpha = source.color().has_alpha() && source.to_rgba8().pixels().any(|p| p.0[3] < 255);
    let scaled = scale(&source, MAX_SIDE);
    let thumb = scale(&scaled, THUMB_SIDE);
    let encode = |img: &DynamicImage| -> Result<Vec<u8>> {
        let mut out = Vec::new();
        let done = if alpha {
            img.to_rgba8().write_with_encoder(PngEncoder::new(&mut out))
        } else {
            img.to_rgb8().write_with_encoder(JpegEncoder::new_with_quality(&mut out, JPEG_QUALITY))
        };
        done.map_err(|_| invalid())?;
        Ok(out)
    };
    Ok(Processed {
        image: encode(&scaled)?,
        thumbnail: encode(&thumb)?,
        content_type: if alpha { "image/png" } else { "image/jpeg" },
        extension: if alpha { "png" } else { "jpg" },
    })
}

/// a/b/0192f7cc.png → a/b/0192f7cc_thumb.png
pub fn thumbnail_key(key: &str) -> String {
    match key.rfind('.') {
        Some(dot) => format!("{}_thumb{}", &key[..dot], &key[dot..]),
        None => format!("{key}_thumb"),
    }
}

#[derive(Clone)]
pub struct Images {
    pub storage: Storage,
    permits: Arc<Semaphore>,
    max_upload_bytes: usize,
    presign_ttl: Duration,
}

impl Images {
    pub fn new(storage: Storage, max_concurrent: usize, max_upload_bytes: usize, presign_ttl: Duration) -> Self {
        Self { storage, permits: Arc::new(Semaphore::new(max_concurrent.max(1))), max_upload_bytes, presign_ttl }
    }

    pub fn url(&self, key: Option<&str>) -> Option<String> {
        key.map(|k| self.storage.url(k, self.presign_ttl))
    }

    /// Deletes every file under the prefix; answers how many
    pub async fn delete_prefix(&self, prefix: &str) -> Result<usize> {
        self.storage.delete_prefix(prefix).await
    }

    /// The bytes of a file of the storage; none when it is not there
    pub async fn read(&self, key: &str) -> Result<Option<Vec<u8>>> {
        self.storage.read(key).await
    }

    pub fn thumbnail_url(&self, key: Option<&str>) -> Option<String> {
        key.map(|k| self.storage.url(&thumbnail_key(k), self.presign_ttl))
    }

    /// 413 above MAX_UPLOAD_BYTES, naming the limit
    pub fn check_size(&self, size: usize) -> Result<()> {
        if size > self.max_upload_bytes {
            return Err(Error::Status(413, "payload_too_large", "Arquivo muito grande",
                format!("O arquivo pode ter no máximo {} MB.", self.max_upload_bytes / (1024 * 1024))));
        }
        Ok(())
    }

    async fn upload(&self, prefix: &str, data: Vec<u8>) -> Result<String> {
        self.check_size(data.len())?;
        let processed = {
            let _permit = self.permits.acquire().await.expect("semaphore");
            tokio::task::spawn_blocking(move || process(&data)).await.map_err(|e| Error::Internal(e.to_string()))??
        };
        let key = format!("{prefix}/{}.{}", uuid::Uuid::now_v7(), processed.extension);
        self.storage.put(&key, processed.image, processed.content_type).await?;
        if let Err(e) = self.storage.put(&thumbnail_key(&key), processed.thumbnail, processed.content_type).await {
            self.delete(&key).await;
            return Err(e);
        }
        Ok(key)
    }

    /// Removes an image and its thumbnail; a failure leaves an orphan, never a failed request
    pub async fn delete(&self, key: &str) {
        for each in [key.to_string(), thumbnail_key(key)] {
            if let Err(e) = self.storage.delete(&each).await {
                tracing::warn!(key = each, error = %e, "Could not delete from the storage");
            }
        }
    }

    /// Uploads the bytes (none removes the image), then runs `swap` with the new key, which
    /// stores it in its transaction and answers the key it replaces. The old files are deleted
    /// only after the commit; if `swap` fails, the new ones are.
    pub async fn replace<T>(&self, prefix: &str, data: Option<Vec<u8>>,
        swap: impl AsyncFnOnce(Option<String>) -> Result<(Option<String>, T)>) -> Result<T> {
        let key = match data {
            Some(d) => Some(self.upload(prefix, d).await?),
            None => None,
        };
        match swap(key.clone()).await {
            Err(e) => {
                if let Some(k) = &key {
                    self.delete(k).await;
                }
                Err(e)
            }
            Ok((previous, value)) => {
                if let Some(p) = previous.filter(|p| key.as_ref() != Some(p)) {
                    self.delete(&p).await;
                }
                Ok(value)
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn png(w: u32, h: u32, alpha: u8) -> Vec<u8> {
        let img = image::RgbaImage::from_pixel(w, h, image::Rgba([10, 20, 30, alpha]));
        let mut out = Vec::new();
        img.write_with_encoder(PngEncoder::new(&mut out)).unwrap();
        out
    }

    #[test]
    fn normalizes_the_images() {
        let p = process(&png(3200, 1600, 255)).unwrap();
        assert_eq!(p.content_type, "image/jpeg");
        let out = image::load_from_memory(&p.image).unwrap();
        assert_eq!((out.width(), out.height()), (1600, 800));
        let thumb = image::load_from_memory(&p.thumbnail).unwrap();
        assert_eq!((thumb.width(), thumb.height()), (320, 160));
        assert_eq!(process(&png(10, 10, 100)).unwrap().content_type, "image/png");
        assert!(matches!(process(b"GIF89a"), Err(Error::Status(415, ..))));
        assert_eq!(thumbnail_key("a/b/x.png"), "a/b/x_thumb.png");
    }
}
