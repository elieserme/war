//! The answers of the lists and the creates (docs/02-api.md §8.1): a page is the array, with
//! the number of matching rows in `X-Total-Count` and the first, last, previous and next pages
//! in `Link`; a create is 201 with the record and its `Location`

use axum::Json;
use axum::http::{HeaderValue, StatusCode, header};
use axum::response::{IntoResponse, Response};
use serde::Serialize;

use crate::extract::Origin;

pub struct Paged<T> {
    pub items: Vec<T>,
    pub total: u64,
    pub page: u64,
    pub size: u64,
    pub origin: Origin,
}

impl<T> Paged<T> {
    pub fn of((items, total, page, size): (Vec<T>, u64, u64, u64), origin: Origin) -> Self {
        Self { items, total, page, size, origin }
    }
}

impl<T: Serialize> IntoResponse for Paged<T> {
    fn into_response(self) -> Response {
        let (page, size) = (self.page, self.size);
        let last = self.total.saturating_sub(1) / size;
        let link = |p: u64, rel: &str| format!("<{}>; rel=\"{rel}\"", self.origin.page_url(p, size));
        let mut links = vec![link(0, "first"), link(last, "last")];
        if page > 0 {
            links.push(link((page - 1).min(last), "previous"));
        }
        if page < last {
            links.push(link(page + 1, "next"));
        }
        let mut response = Json(self.items).into_response();
        let headers = response.headers_mut();
        if let Ok(v) = HeaderValue::from_str(&links.join(", ")) {
            headers.insert(header::LINK, v);
        }
        headers.insert("x-total-count", HeaderValue::from(self.total));
        response
    }
}

/// 201 with the record and where it is
pub fn created<T: Serialize>(view: T, location: &str) -> Response {
    let mut response = (StatusCode::CREATED, Json(view)).into_response();
    if let Ok(v) = HeaderValue::from_str(location) {
        response.headers_mut().insert(header::LOCATION, v);
    }
    response
}
