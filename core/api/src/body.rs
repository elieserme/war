//! The JSON body of a request: a body that does not parse is a 400 worded as the Go API
//! words it ("JSON inválido: o valor de 'user.name' deve ser um texto."), with the path from
//! `serde_path_to_error`; then the rules of `validator`, as a 422 with the camelCase path of
//! each field (`user.name`, `items[0].quantity`).

use std::collections::BTreeMap;

use axum::body::Bytes;
use axum::extract::{FromRequest, Request};
use axum::http::header::CONTENT_TYPE;
use serde::de::DeserializeOwned;
use validator::{Validate, ValidationErrors, ValidationErrorsKind};

use crate::error::{AppError, Problem};


/// A JSON body, checked by its rules
pub struct Body<T>(pub T);

/// The body of a record (POST and PUT of the CRUD): the record, and the id it may bring (a
/// UUID; that it is a v7 is checked by the route). Its rules are checked by the route, after
/// the resource normalizes it (upper case, a CNPJ without punctuation).
pub struct RecordBody<T> {
    pub id: Option<uuid::Uuid>,
    pub body: T,
}

/// A body that may be left out (empty), as its default
pub struct OptionalBody<T>(pub T);

fn parse<T: DeserializeOwned + Validate>(bytes: &[u8]) -> Result<T, AppError> {
    let value: T = deserialize(bytes)?;
    validate(&value)?;
    Ok(value)
}

/// The rules of the body: 422 with the messages of each field
pub fn validate<T: Validate>(value: &T) -> Result<(), AppError> {
    value.validate().map_err(|e| Problem::validation(flatten(&e)).into())
}

fn deserialize<T: DeserializeOwned>(bytes: &[u8]) -> Result<T, AppError> {
    let mut de = serde_json::Deserializer::from_slice(bytes);
    let value: T = serde_path_to_error::deserialize(&mut de).map_err(|e| {
        let path = e.path().to_string();
        let inner = e.into_inner();
        let text = inner.to_string();
        if path == "." || path.is_empty() {
            if inner.is_data() && text.contains("expected struct") || text.contains("expected a map") {
                return Problem::bad_request("JSON inválido: o corpo deve ser um objeto.");
            }
            return Problem::bad_request(format!("JSON inválido: {}", first_line(&text)));
        }
        if inner.is_data() {
            return Problem::bad_request(format!("JSON inválido: o valor de '{}' deve ser {}.", camel_path(&path), describe(&text)));
        }
        Problem::bad_request(format!("JSON inválido: {}", first_line(&text)))
    })?;
    de.end().map_err(|e| Problem::bad_request(format!("JSON inválido: {}", first_line(&e.to_string()))))?;
    Ok(value)
}

fn first_line(text: &str) -> &str {
    text.lines().next().unwrap_or(text)
}

/// What a value of the field should be, from the "expected ..." of serde
fn describe(error: &str) -> &'static str {
    let expected = error.split("expected ").nth(1).unwrap_or("");
    if expected.contains("UUID") {
        "um UUID"
    } else if expected.starts_with("a string") {
        "um texto"
    } else if expected.starts_with("a boolean") {
        "true ou false"
    } else if expected.starts_with('i') || expected.starts_with('u') {
        "um número inteiro"
    } else if expected.starts_with('f') || expected.contains("decimal") || expected.contains("number") {
        "um número"
    } else if expected.starts_with("a sequence") {
        "uma lista"
    } else {
        "um objeto"
    }
}

fn is_json(request: &Request) -> bool {
    request
        .headers()
        .get(CONTENT_TYPE)
        .and_then(|v| v.to_str().ok())
        .is_some_and(|v| v.starts_with("application/json") || v.contains("+json"))
}

impl<S: Send + Sync, T: DeserializeOwned + Validate> FromRequest<S> for Body<T> {
    type Rejection = AppError;

    async fn from_request(request: Request, state: &S) -> Result<Self, Self::Rejection> {
        let json = is_json(&request);
        let bytes = Bytes::from_request(request, state).await.map_err(|_| Problem::of_status(axum::http::StatusCode::PAYLOAD_TOO_LARGE))?;
        if bytes.is_empty() {
            return Err(Problem::bad_request("JSON inválido: o corpo é obrigatório.").into());
        }
        if !json {
            return Err(Problem::unsupported_media_type().into());
        }
        parse(&bytes).map(Body)
    }
}

impl<S: Send + Sync, T: DeserializeOwned + Validate + Default> FromRequest<S> for OptionalBody<T> {
    type Rejection = AppError;

    async fn from_request(request: Request, state: &S) -> Result<Self, Self::Rejection> {
        let json = is_json(&request);
        let bytes = Bytes::from_request(request, state).await.map_err(|_| Problem::of_status(axum::http::StatusCode::PAYLOAD_TOO_LARGE))?;
        if bytes.iter().all(u8::is_ascii_whitespace) {
            return Ok(OptionalBody(T::default()));
        }
        if !json {
            return Err(Problem::unsupported_media_type().into());
        }
        parse(&bytes).map(OptionalBody)
    }
}

impl<S: Send + Sync, T: DeserializeOwned> FromRequest<S> for RecordBody<T> {
    type Rejection = AppError;

    async fn from_request(request: Request, state: &S) -> Result<Self, Self::Rejection> {
        let json = is_json(&request);
        let bytes = Bytes::from_request(request, state).await.map_err(|_| Problem::of_status(axum::http::StatusCode::PAYLOAD_TOO_LARGE))?;
        if bytes.is_empty() {
            return Err(Problem::bad_request("JSON inválido: o corpo é obrigatório.").into());
        }
        if !json {
            return Err(Problem::unsupported_media_type().into());
        }
        let value: serde_json::Value =
            serde_json::from_slice(&bytes).map_err(|e| Problem::bad_request(format!("JSON inválido: {}", first_line(&e.to_string()))))?;
        let id = match value.get("id") {
            None | Some(serde_json::Value::Null) => None,
            Some(v) => Some(v.as_str().and_then(|s| uuid::Uuid::parse_str(s).ok())
                .ok_or_else(|| Problem::bad_request("JSON inválido: o valor de 'id' deve ser um UUID."))?),
        };
        let body = deserialize::<T>(&bytes)?;
        Ok(RecordBody { id, body })
    }
}

/// `user_name` → `userName`
fn camel(name: &str) -> String {
    let mut out = String::with_capacity(name.len());
    let mut upper = false;
    for c in name.chars() {
        if c == '_' {
            upper = true;
        } else if upper {
            out.extend(c.to_uppercase());
            upper = false;
        } else {
            out.push(c);
        }
    }
    out
}

fn camel_path(path: &str) -> String {
    path.split('.').map(|part| match part.split_once('[') {
        Some((name, rest)) => format!("{}[{rest}", camel(name)),
        None => camel(part),
    }).collect::<Vec<_>>().join(".")
}

/// The messages of each field, by its path
pub fn flatten(errors: &ValidationErrors) -> BTreeMap<String, Vec<String>> {
    let mut out = BTreeMap::new();
    walk(errors, "", &mut out);
    out
}

fn walk(errors: &ValidationErrors, prefix: &str, out: &mut BTreeMap<String, Vec<String>>) {
    for (field, kind) in errors.errors() {
        let path = if prefix.is_empty() { camel(field) } else { format!("{prefix}.{}", camel(field)) };
        match kind {
            ValidationErrorsKind::Field(list) => {
                for e in list {
                    // A rule of the elements of a list names the element (`tags[1].<list element>`)
                    let at = match e.params.get("suffix").and_then(|v| v.as_str()) {
                        Some(suffix) => format!("{path}{suffix}"),
                        None => path.clone(),
                    };
                    out.entry(at).or_default().push(e.message.as_deref().unwrap_or("inválido").to_string());
                }
            }
            ValidationErrorsKind::Struct(inner) => walk(inner, &path, out),
            ValidationErrorsKind::List(items) => {
                for (i, inner) in items {
                    walk(inner, &format!("{path}[{i}]"), out);
                }
            }
        }
    }
}

pub use service::rules::not_blank;

#[cfg(test)]
mod tests {
    #[test]
    fn paths_are_camel_case() {
        assert_eq!(super::camel_path("user.accept_terms"), "user.acceptTerms");
        assert_eq!(super::camel_path("items[0].unit_price"), "items[0].unitPrice");
    }
}
