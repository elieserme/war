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

/// At most `integer` digits before the point and `fraction` after (Bean Validation `@Digits`)
pub fn digits(value: &rust_decimal::Decimal, integer: u32, fraction: u32) -> Result<(), ValidationError> {
    let d = value.normalize();
    let text = d.abs().trunc().to_string();
    let whole = if text == "0" { 0 } else { text.len() as u32 };
    if whole > integer || d.scale() > fraction {
        return Err(error("digits", format!("valor numérico fora do limite (<{integer} dígitos>.<{fraction} dígitos> esperados)")));
    }
    Ok(())
}

/// A decimal of a percent of 0 to 100 with 4 places (the fees)
pub fn percent(value: &rust_decimal::Decimal) -> Result<(), ValidationError> {
    between(value, rust_decimal::Decimal::ZERO, rust_decimal::Decimal::ONE_HUNDRED)?;
    digits(value, 3, 4)
}

pub fn blank_null(text: &mut Option<String>) {
    *text = text.take().map(|t| t.trim().to_string()).filter(|t| !t.is_empty());
}

/// Each text of a list not blank and at most `max` characters; the error names the element
/// (`tags[1].<list element>`, by the `suffix` the HTTP layer appends to the path)
pub fn elements(list: &[String], max: usize) -> Result<(), ValidationError> {
    for (i, text) in list.iter().enumerate() {
        let message = if text.trim().is_empty() {
            BLANK.to_string()
        } else if text.chars().count() > max {
            format!("tamanho deve ser entre 0 e {max}")
        } else {
            continue;
        };
        let mut e = error("element", message);
        e.add_param("suffix".into(), &format!("[{i}].<list element>"));
        return Err(e);
    }
    Ok(())
}

/// A list of at most `max` items
pub fn at_most<T>(list: &[T], max: usize) -> Result<(), ValidationError> {
    if list.len() > max {
        return Err(error("length", format!("tamanho deve ser entre 0 e {max}")));
    }
    Ok(())
}

/// A day before today (in São Paulo)
pub fn past(day: &chrono::NaiveDate) -> Result<(), ValidationError> {
    if *day >= crate::clock::today() {
        return Err(error("past", "deve ser uma data passada"));
    }
    Ok(())
}

/// One of the values of the pattern `a|b|c`, with the message of the pattern
pub fn one_of(value: &str, options: &str) -> Result<(), ValidationError> {
    if options.split('|').any(|o| o == value) {
        return Ok(());
    }
    Err(error("pattern", format!("deve corresponder a \"{options}\"")))
}

/// Lower case, without spaces; blank is none
pub fn email(text: &mut Option<String>) {
    *text = text.take().map(|t| t.trim().to_lowercase()).filter(|t| !t.is_empty());
}

/// A plain e-mail check, as the Go and .NET APIs do it
pub fn is_email(text: &str) -> bool {
    let Some(at) = text.rfind('@') else { return false };
    let (local, domain) = (&text[..at], &text[at + 1..]);
    let atext = |c: char| c.is_ascii_alphanumeric() || "!#$%&'*+/=?^_`{|}~-".contains(c);
    let label = |l: &str| {
        !l.is_empty() && l.chars().all(|c| c.is_ascii_alphanumeric() || c == '-') && !l.starts_with('-') && !l.ends_with('-')
    };
    !local.is_empty() && !domain.is_empty() && local.split('.').all(|p| !p.is_empty() && p.chars().all(atext)) && domain.split('.').all(label)
}

pub fn email_shape(text: &str) -> Result<(), ValidationError> {
    if is_email(text) { Ok(()) } else { Err(error("email", EMAIL)) }
}
