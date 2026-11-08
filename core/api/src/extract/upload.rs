//! The file of a multipart upload (field `file`) and the other fields of the form (an
//! `altText`): 415 for another content type, 422 without the file, 413 above the body limit

use std::collections::HashMap;

use axum::extract::{FromRequest, Multipart, Request};
use axum::http::{StatusCode, header};

use crate::error::{AppError, Problem};
use crate::state::AppState;

pub struct Upload {
    pub file: Vec<u8>,
    pub fields: HashMap<String, String>,
}

fn failed(e: axum::extract::multipart::MultipartError) -> AppError {
    if e.status() == StatusCode::PAYLOAD_TOO_LARGE {
        Problem::of_status(StatusCode::PAYLOAD_TOO_LARGE).into()
    } else {
        Problem::bad_request(e.body_text()).into()
    }
}

impl FromRequest<AppState> for Upload {
    type Rejection = AppError;

    async fn from_request(req: Request, state: &AppState) -> Result<Self, Self::Rejection> {
        let kind = req.headers().get(header::CONTENT_TYPE).and_then(|v| v.to_str().ok()).unwrap_or_default();
        if !kind.to_ascii_lowercase().starts_with("multipart/form-data") {
            return Err(Problem::unsupported_media_type().into());
        }
        let mut form = Multipart::from_request(req, state).await.map_err(|_| Problem::unsupported_media_type())?;
        let mut file = None;
        let mut fields = HashMap::new();
        while let Some(part) = form.next_field().await.map_err(failed)? {
            let name = part.name().unwrap_or_default().to_string();
            let data = part.bytes().await.map_err(failed)?;
            if name == "file" && file.is_none() {
                file = Some(data.to_vec());
            } else {
                fields.entry(name).or_insert_with(|| String::from_utf8_lossy(&data).into_owned());
            }
        }
        let file = file.ok_or_else(|| service::error::Error::invalid("file", "Envie a imagem no campo file."))?;
        Ok(Upload { file, fields })
    }
}
