//! Where the request came to (behind a proxy, its X-Forwarded-Proto and X-Forwarded-Host) and
//! its query parameters in their order: the filters read them, and the `Link` of a page and
//! the `Location` of a create are written with them

use std::convert::Infallible;

use axum::extract::FromRequestParts;
use axum::http::request::Parts;

#[derive(Debug, Clone)]
pub struct Origin {
    pub scheme: String,
    pub host: String,
    pub path: String,
    pub params: Vec<(String, String)>,
}

impl Origin {
    /// The URL of the request without its query
    pub fn url(&self) -> String {
        format!("{}://{}{}", self.scheme, self.host, self.path)
    }

    /// The URL with the parameters, but `page` and `size`, then those of the page
    pub fn page_url(&self, page: u64, size: u64) -> String {
        let mut q: Vec<String> = self
            .params
            .iter()
            .filter(|(k, _)| k != "page" && k != "size")
            .map(|(k, v)| format!("{}={}", escape(k), escape(v)))
            .collect();
        q.push(format!("page={page}&size={size}"));
        format!("{}?{}", self.url(), q.join("&"))
    }
}

/// Uri.EscapeDataString: everything but the unreserved characters
fn escape(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    for b in text.bytes() {
        if b.is_ascii_alphanumeric() || b"-_.~".contains(&b) {
            out.push(b as char);
        } else {
            out.push_str(&format!("%{b:02X}"));
        }
    }
    out
}

fn first(parts: &Parts, name: &str) -> Option<String> {
    parts
        .headers
        .get(name)
        .and_then(|v| v.to_str().ok())
        .and_then(|v| v.split(',').next())
        .map(|v| v.trim().to_string())
        .filter(|v| !v.is_empty())
}

impl<S: Send + Sync> FromRequestParts<S> for Origin {
    type Rejection = Infallible;

    async fn from_request_parts(parts: &mut Parts, _: &S) -> Result<Self, Self::Rejection> {
        let host = first(parts, "x-forwarded-host")
            .or_else(|| parts.headers.get(axum::http::header::HOST).and_then(|v| v.to_str().ok()).map(str::to_string))
            .or_else(|| parts.uri.authority().map(|a| a.to_string()))
            .unwrap_or_else(|| "localhost".into());
        let params = parts
            .uri
            .query()
            .map(|q| url::form_urlencoded::parse(q.as_bytes()).map(|(k, v)| (k.into_owned(), v.into_owned())).collect())
            .unwrap_or_default();
        Ok(Origin {
            scheme: first(parts, "x-forwarded-proto").unwrap_or_else(|| "http".into()),
            host,
            path: parts.uri.path().to_string(),
            params,
        })
    }
}

#[cfg(test)]
mod tests {
    #[test]
    fn links_keep_the_filters() {
        let o = super::Origin {
            scheme: "http".into(), host: "h".into(), path: "/v1/roles".into(),
            params: vec![("q".into(), "a b".into()), ("page".into(), "3".into())],
        };
        assert_eq!(o.page_url(0, 20), "http://h/v1/roles?q=a%20b&page=0&size=20");
    }
}
