//! Bean Validation of the request bodies, with its messages in pt-BR: a failure answers 422
//! validation_error with the path of the field (user.email, items[0].quantity).

use std::collections::HashMap;
use std::sync::{LazyLock, Mutex};

use regex::Regex;
use rust_decimal::Decimal;

use super::model::Val;
use super::problem::Errors;

#[derive(Clone, Copy, Debug)]
pub enum Rule {
    NotNull,
    NotBlank,
    NotEmpty,
    Size(usize, usize),
    Min(i64),
    Max(i64),
    /// The limit, and whether it is inclusive
    DecimalMin(&'static str, bool),
    DecimalMax(&'static str, bool),
    /// Integer and fraction digits
    Digits(u32, u32),
    /// The regex (the whole value must match), and a message replacing the default
    Pattern(&'static str, Option<&'static str>),
    Email,
    Past,
    AssertTrue,
    /// The rules of each text of a list (List<@NotBlank @Size(max = 50) String>): whether
    /// blank texts are refused, and the longest text
    Elements(bool, usize),
}

pub const fn max(n: usize) -> Rule {
    Rule::Size(0, n)
}

static PATTERNS: LazyLock<Mutex<HashMap<&'static str, Regex>>> =
    LazyLock::new(|| Mutex::new(HashMap::new()));

/// Whether the whole text matches the regex (compiled once per pattern)
pub fn matches(pattern: &'static str, text: &str) -> bool {
    let mut cache = PATTERNS.lock().unwrap_or_else(|e| e.into_inner());
    let regex = cache
        .entry(pattern)
        .or_insert_with(|| Regex::new(&format!("^(?:{pattern})$")).expect("valid pattern"));
    regex.is_match(text)
}

static EMAIL_LOCAL: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(r"^[a-zA-Z0-9!#$%&'*+/=?^_`{|}~-]+(\.[a-zA-Z0-9!#$%&'*+/=?^_`{|}~-]+)*$").unwrap()
});
static EMAIL_DOMAIN: LazyLock<Regex> = LazyLock::new(|| {
    Regex::new(
        r"^([a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?)(\.[a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?)*$",
    )
    .unwrap()
});

pub fn is_email(text: &str) -> bool {
    match text.rfind('@') {
        Some(at) if at > 0 && at < text.len() - 1 => {
            EMAIL_LOCAL.is_match(&text[..at]) && EMAIL_DOMAIN.is_match(&text[at + 1..])
        }
        _ => false,
    }
}

// The length as Java and .NET count it: UTF-16 code units
fn length(text: &str) -> usize {
    text.encode_utf16().count()
}

fn number(value: &Val) -> Option<Decimal> {
    match value {
        Val::Int(n) => Some(Decimal::from(*n)),
        Val::Decimal(d) => Some(*d),
        _ => None,
    }
}

impl Rule {
    /// The message of a failure; None when the value passes
    pub fn check(&self, value: &Val) -> Option<String> {
        match self {
            Rule::NotNull => value.is_null().then(|| "não deve ser nulo".into()),
            Rule::NotBlank => match value {
                Val::Null => Some("não deve estar em branco".into()),
                Val::Text(text) if text.trim().is_empty() => {
                    Some("não deve estar em branco".into())
                }
                _ => None,
            },
            Rule::NotEmpty => match value {
                Val::Null => Some("não deve estar vazio".into()),
                Val::Text(text) if text.is_empty() => Some("não deve estar vazio".into()),
                Val::TextList(list) if list.is_empty() => Some("não deve estar vazio".into()),
                Val::UuidList(list) if list.is_empty() => Some("não deve estar vazio".into()),
                Val::Json(serde_json::Value::Array(list)) if list.is_empty() => {
                    Some("não deve estar vazio".into())
                }
                _ => None,
            },
            Rule::Size(min, max) => {
                let n = match value {
                    Val::Text(text) => length(text),
                    Val::TextList(list) => list.len(),
                    Val::UuidList(list) => list.len(),
                    Val::Json(serde_json::Value::Array(list)) => list.len(),
                    _ => return None,
                };
                (n < *min || n > *max).then(|| format!("tamanho deve ser entre {min} e {max}"))
            }
            Rule::Min(min) => number(value)
                .filter(|n| *n < Decimal::from(*min))
                .map(|_| format!("deve ser maior que ou igual à {min}")),
            Rule::Max(max) => number(value)
                .filter(|n| *n > Decimal::from(*max))
                .map(|_| format!("deve ser menor que ou igual à {max}")),
            Rule::DecimalMin(limit, inclusive) => {
                let n = number(value)?;
                let bound: Decimal = limit.parse().ok()?;
                if *inclusive {
                    (n < bound).then(|| format!("deve ser maior que ou igual à {limit}"))
                } else {
                    (n <= bound).then(|| format!("deve ser maior que {limit}"))
                }
            }
            Rule::DecimalMax(limit, inclusive) => {
                let n = number(value)?;
                let bound: Decimal = limit.parse().ok()?;
                if *inclusive {
                    (n > bound).then(|| format!("deve ser menor que ou igual à {limit}"))
                } else {
                    (n >= bound).then(|| format!("deve ser menor que {limit}"))
                }
            }
            Rule::Digits(integer, fraction) => {
                let Val::Decimal(d) = value else { return None };
                let normalized = d.abs().normalize();
                let text = normalized.to_string();
                let (int_part, frac_part) = text.split_once('.').unwrap_or((&text, ""));
                let int_digits = int_part.trim_start_matches('0').len() as u32;
                let frac_digits = frac_part.trim_end_matches('0').len() as u32;
                (int_digits > *integer || frac_digits > *fraction)
                    .then(|| format!("valor numérico fora do limite (<{integer} dígitos>.<{fraction} dígitos> esperados)"))
            }
            Rule::Pattern(pattern, message) => match value {
                Val::Text(text) if !matches(pattern, text) => Some(
                    message
                        .map(str::to_string)
                        .unwrap_or_else(|| format!("deve corresponder a \"{pattern}\"")),
                ),
                _ => None,
            },
            Rule::Email => match value {
                Val::Text(text) if !text.is_empty() && !is_email(text) => {
                    Some("deve ser um endereço de e-mail bem formado".into())
                }
                _ => None,
            },
            Rule::Past => match value {
                Val::Date(date) if *date >= super::ids::today() => {
                    Some("deve ser uma data passada".into())
                }
                Val::Instant(at) if *at >= chrono::Utc::now() => {
                    Some("deve ser uma data passada".into())
                }
                _ => None,
            },
            Rule::AssertTrue => {
                matches!(value, Val::Bool(false)).then(|| "deve ser verdadeiro".into())
            }
            // Checked per element by check(), under the path of each one
            Rule::Elements(..) => None,
        }
    }
}

/// Checks the rules of one value into errors, under its path
pub fn check(errors: &mut Errors, path: &str, value: &Val, rules: &[Rule]) {
    for rule in rules {
        if let Some(message) = rule.check(value) {
            errors.add(path, message);
        }
        if let (Rule::Elements(not_blank, max), Val::TextList(texts)) = (rule, value) {
            for (i, text) in texts.iter().enumerate() {
                let at = format!("{path}[{i}].<list element>");
                if *not_blank && text.trim().is_empty() {
                    errors.add(&at, "não deve estar em branco");
                }
                if length(text) > *max {
                    errors.add(&at, format!("tamanho deve ser entre 0 e {max}"));
                }
            }
        }
    }
}

/// The rules of a text of a handwritten body
pub fn text(errors: &mut Errors, path: &str, value: &Option<String>, rules: &[Rule]) {
    check(errors, path, &Val::from(value.clone()), rules);
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn messages() {
        let t = |s: &str| Val::Text(s.to_string());
        assert_eq!(
            Rule::NotBlank.check(&t("  ")).unwrap(),
            "não deve estar em branco"
        );
        assert_eq!(
            max(3).check(&t("abcd")).unwrap(),
            "tamanho deve ser entre 0 e 3"
        );
        assert_eq!(
            Rule::Min(0).check(&Val::Int(-1)).unwrap(),
            "deve ser maior que ou igual à 0"
        );
        assert!(
            Rule::Pattern("#([0-9a-fA-F]{3}|[0-9a-fA-F]{6})", None)
                .check(&t("#fff"))
                .is_none()
        );
        assert_eq!(
            Rule::Pattern("[0-9]{3}", None).check(&t("12a")).unwrap(),
            "deve corresponder a \"[0-9]{3}\""
        );
        assert!(Rule::Email.check(&t("a@b.com")).is_none());
        assert!(Rule::Email.check(&t("bad")).is_some());
        assert!(
            Rule::Digits(3, 4)
                .check(&Val::Decimal("100.12345".parse().unwrap()))
                .is_some()
        );
        assert!(
            Rule::Digits(3, 4)
                .check(&Val::Decimal("100.1200".parse().unwrap()))
                .is_none()
        );
    }
}
