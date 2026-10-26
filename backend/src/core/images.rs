//! Images kept in the storage (02 §9.2, §9.3): {prefix}/{uuid v7}.{ext} and its
//! {uuid v7}_thumb.{ext}. Keys are never reused, so objects are cached forever.

use std::collections::HashMap;
use std::future::Future;
use std::io::Cursor;
use std::sync::Arc;
use std::time::Duration;

use axum::extract::{FromRequest, Multipart, Request};
use axum::http::header::CONTENT_TYPE;
use image::codecs::jpeg::JpegEncoder;
use image::codecs::png::PngEncoder;
use image::imageops::FilterType;
use image::{DynamicImage, ImageDecoder, ImageReader};
use tokio::sync::Semaphore;

use super::ids;
use super::problem::{ApiError, ApiResult, Problem};
use super::settings::Settings;
use super::storage::Storage;

const CACHE_CONTROL: &str = "public, max-age=31536000, immutable";
const MAX_INPUT_SIDE: u32 = 8000;
const MAX_SIDE: u32 = 1600;
const THUMB_SIDE: u32 = 320;
const JPEG_QUALITY: u8 = 82;

pub struct Processed {
    pub image: Vec<u8>,
    pub thumbnail: Vec<u8>,
    pub content_type: &'static str,
    pub extension: &'static str,
}

fn is_jpeg(b: &[u8]) -> bool {
    b.len() >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF
}

fn is_png(b: &[u8]) -> bool {
    b.starts_with(&[0x89, b'P', b'N', b'G', 13, 10, 0x1A, 10])
}

fn is_webp(b: &[u8]) -> bool {
    b.len() >= 12 && &b[0..4] == b"RIFF" && &b[8..12] == b"WEBP"
}

fn invalid() -> Problem {
    Problem::field("file", "Imagem inválida ou corrompida.")
}

/// Normalizes an uploaded image (02 §9.3): JPEG, PNG or WebP by content, at most 8000×8000,
/// turned by the EXIF orientation, without metadata, at most 1600 px on the longest side plus
/// a 320 px thumbnail. Written as JPEG (quality 82), or PNG when there is transparency.
pub fn process(bytes: &[u8]) -> Result<Processed, Problem> {
    if !is_jpeg(bytes) && !is_png(bytes) && !is_webp(bytes) {
        return Err(Problem::new(
            415,
            "unsupported_media_type",
            "Tipo de arquivo não suportado",
            "Envie uma imagem JPEG, PNG ou WebP.",
        ));
    }
    let reader = ImageReader::new(Cursor::new(bytes))
        .with_guessed_format()
        .map_err(|_| invalid())?;
    let mut decoder = reader.into_decoder().map_err(|_| invalid())?;
    let (width, height) = decoder.dimensions();
    if width > MAX_INPUT_SIDE || height > MAX_INPUT_SIDE {
        return Err(Problem::field(
            "file",
            "A imagem pode ter no máximo 8000×8000 pixels.",
        ));
    }
    let orientation = decoder
        .orientation()
        .unwrap_or(image::metadata::Orientation::NoTransforms);
    let mut source = DynamicImage::from_decoder(decoder).map_err(|_| invalid())?;
    source.apply_orientation(orientation);
    let alpha = source.color().has_alpha();
    let image = scale(&source, MAX_SIDE);
    let thumbnail = scale(&image, THUMB_SIDE);
    Ok(if alpha {
        Processed {
            image: png(&image)?,
            thumbnail: png(&thumbnail)?,
            content_type: "image/png",
            extension: "png",
        }
    } else {
        Processed {
            image: jpeg(&image)?,
            thumbnail: jpeg(&thumbnail)?,
            content_type: "image/jpeg",
            extension: "jpg",
        }
    })
}

// Fits the longest side in max_side, never enlarging
fn scale(source: &DynamicImage, max_side: u32) -> DynamicImage {
    let longest = source.width().max(source.height());
    if longest <= max_side {
        return source.clone();
    }
    let ratio = max_side as f64 / longest as f64;
    let width = ((source.width() as f64 * ratio).round() as u32).max(1);
    let height = ((source.height() as f64 * ratio).round() as u32).max(1);
    source.resize_exact(width, height, FilterType::Lanczos3)
}

fn jpeg(image: &DynamicImage) -> Result<Vec<u8>, Problem> {
    let mut out = vec![];
    image
        .to_rgb8()
        .write_with_encoder(JpegEncoder::new_with_quality(&mut out, JPEG_QUALITY))
        .map_err(|_| invalid())?;
    Ok(out)
}

fn png(image: &DynamicImage) -> Result<Vec<u8>, Problem> {
    let mut out = vec![];
    image
        .to_rgba8()
        .write_with_encoder(PngEncoder::new(&mut out))
        .map_err(|_| invalid())?;
    Ok(out)
}

pub struct Images {
    pub storage: Arc<dyn Storage>,
    // Decoding takes a lot of memory, so at most IMAGE_MAX_CONCURRENT run at once
    permits: Semaphore,
    max_upload_bytes: usize,
    presign_ttl: Duration,
}

impl Images {
    pub fn new(storage: Arc<dyn Storage>, settings: &Settings) -> Self {
        Images {
            storage,
            permits: Semaphore::new(settings.image_max_concurrent),
            max_upload_bytes: settings.max_upload_bytes,
            presign_ttl: Duration::from_secs(settings.s3_presign_ttl_seconds),
        }
    }

    pub fn url(&self, key: Option<&str>) -> Option<String> {
        let key = key?;
        Some(
            self.storage
                .public_url(key)
                .unwrap_or_else(|| self.storage.presigned_get(key, self.presign_ttl, None)),
        )
    }

    pub fn thumbnail_url(&self, key: Option<&str>) -> Option<String> {
        self.url(key.map(thumbnail_key).as_deref())
    }

    /// 413 above MAX_UPLOAD_BYTES, naming the limit
    pub fn check_size(&self, size: usize) -> Result<(), Problem> {
        if size > self.max_upload_bytes {
            return Err(Problem::new(
                413,
                "payload_too_large",
                "Arquivo muito grande",
                format!(
                    "O arquivo pode ter no máximo {} MB.",
                    self.max_upload_bytes / (1024 * 1024)
                ),
            ));
        }
        Ok(())
    }

    async fn upload(&self, prefix: &str, bytes: Vec<u8>) -> ApiResult<String> {
        self.check_size(bytes.len())?;
        let processed = {
            let _permit = self
                .permits
                .acquire()
                .await
                .map_err(|e| ApiError::Internal(e.to_string()))?;
            tokio::task::spawn_blocking(move || process(&bytes))
                .await
                .map_err(|e| ApiError::Internal(e.to_string()))??
        };
        let key = format!("{prefix}/{}.{}", ids::new_id(), processed.extension);
        self.storage
            .put(&key, processed.image, processed.content_type, CACHE_CONTROL)
            .await
            .map_err(ApiError::Internal)?;
        if let Err(e) = self
            .storage
            .put(
                &thumbnail_key(&key),
                processed.thumbnail,
                processed.content_type,
                CACHE_CONTROL,
            )
            .await
        {
            self.delete(&key).await;
            return Err(ApiError::Internal(e));
        }
        Ok(key)
    }

    /// A failure leaves an orphan behind, never a failed request
    pub async fn delete(&self, key: &str) {
        for each in [key.to_string(), thumbnail_key(key)] {
            if let Err(e) = self.storage.delete(&each).await {
                tracing::warn!("Could not delete {each} from the storage: {e}");
            }
        }
    }

    /// Uploads the bytes (None removes the image), then runs swap with the new key, which
    /// stores it (in its transaction) and returns the key it replaces. The old objects are
    /// deleted only after the commit; if swap fails, the new ones are deleted.
    pub async fn replace<F, Fut>(
        &self,
        prefix: &str,
        bytes: Option<Vec<u8>>,
        swap: F,
    ) -> ApiResult<()>
    where
        F: FnOnce(Option<String>) -> Fut,
        Fut: Future<Output = ApiResult<Option<String>>>,
    {
        let key = match bytes {
            Some(bytes) => Some(self.upload(prefix, bytes).await?),
            None => None,
        };
        let previous = match swap(key.clone()).await {
            Ok(previous) => previous,
            Err(e) => {
                if let Some(key) = &key {
                    self.delete(key).await;
                }
                return Err(e);
            }
        };
        if let Some(previous) = previous
            && Some(&previous) != key.as_ref()
        {
            self.delete(&previous).await;
        }
        Ok(())
    }
}

/// a/b/0192f7cc.png -> a/b/0192f7cc_thumb.png
pub fn thumbnail_key(key: &str) -> String {
    match key.rfind('.') {
        Some(dot) => format!("{}_thumb{}", &key[..dot], &key[dot..]),
        None => format!("{key}_thumb"),
    }
}

/// The file of a multipart upload (field "file") and the other fields of the form (an
/// altText): 415 for another content type, 422 without the file
pub struct Upload(pub Vec<u8>, pub HashMap<String, String>);

impl<S: Send + Sync> FromRequest<S> for Upload {
    type Rejection = ApiError;

    async fn from_request(request: Request, state: &S) -> Result<Self, Self::Rejection> {
        let multipart = request
            .headers()
            .get(CONTENT_TYPE)
            .and_then(|v| v.to_str().ok())
            .is_some_and(|v| v.to_ascii_lowercase().starts_with("multipart/form-data"));
        if !multipart {
            return Err(Problem::unsupported_media_type().into());
        }
        let mut form = Multipart::from_request(request, state)
            .await
            .map_err(|_| Problem::unsupported_media_type())?;
        let (mut file, mut fields) = (None, HashMap::new());
        loop {
            let field = form
                .next_field()
                .await
                .map_err(|e| multipart_error(e.status().as_u16(), e.body_text()))?;
            let Some(field) = field else { break };
            let name = field.name().unwrap_or("").to_string();
            if name == "file" && file.is_none() {
                let bytes = field
                    .bytes()
                    .await
                    .map_err(|e| multipart_error(e.status().as_u16(), e.body_text()))?;
                file = Some(bytes.to_vec());
            } else {
                let text = field
                    .text()
                    .await
                    .map_err(|e| multipart_error(e.status().as_u16(), e.body_text()))?;
                fields.entry(name).or_insert(text);
            }
        }
        match file {
            Some(bytes) => Ok(Upload(bytes, fields)),
            None => Err(Problem::field("file", "Envie a imagem no campo file.").into()),
        }
    }
}

fn multipart_error(status: u16, text: String) -> ApiError {
    if status == 413 {
        Problem::too_large().into()
    } else {
        Problem::bad_request(text).into()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn scales_and_keeps_transparency() {
        let mut png_bytes = vec![];
        DynamicImage::new_rgba8(2000, 1000)
            .write_to(&mut Cursor::new(&mut png_bytes), image::ImageFormat::Png)
            .unwrap();
        let processed = process(&png_bytes).unwrap();
        assert_eq!(processed.content_type, "image/png");
        let image = image::load_from_memory(&processed.image).unwrap();
        assert_eq!((image.width(), image.height()), (1600, 800));
        let thumbnail = image::load_from_memory(&processed.thumbnail).unwrap();
        assert_eq!((thumbnail.width(), thumbnail.height()), (320, 160));

        let mut jpeg_bytes = vec![];
        DynamicImage::new_rgb8(100, 50)
            .write_to(&mut Cursor::new(&mut jpeg_bytes), image::ImageFormat::Jpeg)
            .unwrap();
        let processed = process(&jpeg_bytes).unwrap();
        assert_eq!(
            (processed.content_type, processed.extension),
            ("image/jpeg", "jpg")
        );

        assert_eq!(process(b"not an image").err().unwrap().status, 415);
        assert_eq!(thumbnail_key("a/b/c.png"), "a/b/c_thumb.png");
    }
}
