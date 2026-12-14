use axum::{
    Json,
    http::{HeaderMap, HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
};
use serde::{Deserialize, Serialize};
use utoipa::IntoParams;

use crate::core::error::{AppError, AppResult};

pub const DEFAULT_PAGE_SIZE: i64 = 20;
pub const MAX_PAGE_SIZE: i64 = 500;

#[derive(Debug, Clone, Deserialize, IntoParams)]
pub struct PageQuery {
    pub page: Option<i64>,
    pub size: Option<i64>,
    pub q: Option<String>,
    pub sort: Option<String>,
}

impl PageQuery {
    pub fn of(page: Option<i64>, size: Option<i64>) -> Self {
        Self {
            page,
            size,
            q: None,
            sort: None,
        }
    }

    pub fn resolve(&self) -> AppResult<(i64, i64)> {
        self.paging()
    }

    pub fn paging(&self) -> AppResult<(i64, i64)> {
        let page = self.page.unwrap_or(0);
        let size = self.size.unwrap_or(DEFAULT_PAGE_SIZE);
        if page < 0 {
            return Err(AppError::bad_request("O parâmetro 'page' deve ser >= 0."));
        }
        if size <= 0 {
            return Err(AppError::bad_request("O parâmetro 'size' deve ser > 0."));
        }
        Ok((page, size.min(MAX_PAGE_SIZE)))
    }
}

/// Paginated JSON array response carrying `X-Total-Count` and RFC 8288 `Link` headers (02 §8.1).
pub struct PageResponse<T: Serialize> {
    pub items: Vec<T>,
    pub page: i64,
    pub size: i64,
    pub total: i64,
    pub base_path: String,
}

impl<T: Serialize> PageResponse<T> {
    pub fn new(
        items: Vec<T>,
        page: i64,
        size: i64,
        total: i64,
        base_path: impl Into<String>,
    ) -> Self {
        Self {
            items,
            page,
            size,
            total,
            base_path: base_path.into(),
        }
    }
}

impl<T: Serialize> IntoResponse for PageResponse<T> {
    fn into_response(self) -> Response {
        let mut headers = HeaderMap::new();
        if let Ok(v) = HeaderValue::from_str(&self.total.to_string()) {
            headers.insert("x-total-count", v);
        }
        let last_page = if self.total == 0 {
            0
        } else {
            (self.total - 1) / self.size
        };
        let mut links = Vec::new();
        links.push(format!("<{}?page=0&size={}>; rel=\"first\"", self.base_path, self.size));
        links.push(format!("<{}?page={}&size={}>; rel=\"last\"", self.base_path, last_page, self.size));
        if self.page > 0 {
            links.push(format!(
                "<{}?page={}&size={}>; rel=\"prev\"",
                self.base_path,
                self.page - 1,
                self.size
            ));
        }
        if self.page < last_page {
            links.push(format!(
                "<{}?page={}&size={}>; rel=\"next\"",
                self.base_path,
                self.page + 1,
                self.size
            ));
        }
        if let Ok(v) = HeaderValue::from_str(&links.join(", ")) {
            headers.insert(header::LINK, v);
        }
        (StatusCode::OK, headers, Json(self.items)).into_response()
    }
}

/// Escapes `%`, `_`, `\` for safe PostgreSQL `LIKE` / `search_text` queries.
pub fn search_pattern(input: &str) -> String {
    let escaped = input
        .trim()
        .replace('\\', "\\\\")
        .replace('%', "\\%")
        .replace('_', "\\_");
    format!("%{escaped}%")
}
