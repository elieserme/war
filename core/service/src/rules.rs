//! The rules of the bodies that `validator` does not have, with the messages of the contract
//! (the Bean Validation messages of the Java API, in pt-BR)

use validator::ValidationError;

pub const NULL: &str = "não deve ser nulo";
pub const BLANK: &str = "não deve estar em branco";
pub const EMPTY: &str = "não deve estar vazio";
pub const EMAIL: &str = "deve ser um endereço de e-mail bem formado";

pub fn error(code: &'static str, message: impl Into<String>) -> ValidationError {
    let mut e = ValidationError::new(code);
    e.message = Some(message.into().into());
    e
}

/// Not empty nor only spaces (a missing value is the `required` rule, with the same message)
pub fn not_blank(value: &str) -> Result<(), ValidationError> {
    if value.trim().is_empty() {
        return Err(error("not_blank", BLANK));
    }
    Ok(())
}

pub fn not_empty<T>(list: &[T]) -> Result<(), ValidationError> {
    if list.is_empty() {
        return Err(error("not_empty", EMPTY));
    }
    Ok(())
}

/// `#rgb`, `#rrggbb` or `#rrggbbaa`, as the admin's color input sends it
pub fn rgb(value: &str) -> Result<(), ValidationError> {
    let hex = value.strip_prefix('#').unwrap_or("");
    if value.starts_with('#') && [3, 6, 8].contains(&hex.len()) && hex.bytes().all(|b| b.is_ascii_hexdigit()) {
        return Ok(());
    }
    Err(error("pattern", "deve corresponder a \"#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\""))
}

/// Between the bounds, inclusive, with the message of the bound passed
pub fn between<T: PartialOrd + std::fmt::Display>(value: &T, min: T, max: T) -> Result<(), ValidationError> {
    if *value < min {
        return Err(error("range", format!("deve ser maior que ou igual à {min}")));
    }
    if *value > max {
        return Err(error("range", format!("deve ser menor que ou igual à {max}")));
    }
    Ok(())
}

pub fn upper(text: &mut Option<String>) {
    if let Some(t) = text {
        *t = t.to_uppercase();
    }
}

pub fn trim_upper(text: &mut Option<String>) {
    if let Some(t) = text {
        *t = t.trim().to_uppercase();
    }
}
