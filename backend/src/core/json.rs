//! The JSON conventions of the API (01 §5): camelCase, nulls written; money, quantities and
//! percentages as strings with the scale of their column ("1234.50"), taken as strings or
//! numbers; instants as Java writes them (2026-10-25T02:28:28.486282Z).

use chrono::{DateTime, NaiveDate, NaiveDateTime, Timelike, Utc};
use rust_decimal::Decimal;
use serde::{Serialize, Serializer};
use serde_json::Value;

/// Java's Instant.toString: the fraction in groups of 3 digits, none when zero
pub fn instant(value: &DateTime<Utc>) -> String {
    let base = value.format("%Y-%m-%dT%H:%M:%S").to_string();
    let nanos = value.nanosecond() % 1_000_000_000;
    if nanos == 0 {
        return base + "Z";
    }
    let fraction = format!("{nanos:09}");
    let fraction = if fraction.ends_with("000000") {
        &fraction[..3]
    } else if fraction.ends_with("000") {
        &fraction[..6]
    } else {
        &fraction[..]
    };
    format!("{base}.{fraction}Z")
}

/// An instant with an offset (2026-10-25T02:28:28Z, ...-03:00), or without one as UTC
pub fn parse_instant(text: &str) -> Option<DateTime<Utc>> {
    if let Ok(value) = DateTime::parse_from_rfc3339(text) {
        return Some(value.with_timezone(&Utc));
    }
    NaiveDateTime::parse_from_str(text, "%Y-%m-%dT%H:%M:%S%.f")
        .ok()
        .map(|naive| naive.and_utc())
}

pub fn parse_date(text: &str) -> Option<NaiveDate> {
    if text.len() != 10 {
        return None;
    }
    NaiveDate::parse_from_str(text, "%Y-%m-%d").ok()
}

/// A decimal with the scale of its column ("12.50" for numeric(15,2))
pub fn decimal(value: &Decimal, scale: u32) -> String {
    let mut scaled = value.round_dp(scale);
    scaled.rescale(scale);
    scaled.to_string()
}

/// A decimal of the body: a string or a number, kept exactly (serde_json keeps the digits)
pub fn parse_decimal(value: &Value) -> Option<Decimal> {
    let text = match value {
        Value::String(text) => text.trim().to_string(),
        Value::Number(number) => number.to_string(),
        _ => return None,
    };
    text.parse::<Decimal>()
        .ok()
        .or_else(|| Decimal::from_scientific(&text).ok())
}

/// Serializes an instant field as instant() does
pub fn ser_instant<S: Serializer>(value: &DateTime<Utc>, serializer: S) -> Result<S::Ok, S::Error> {
    serializer.serialize_str(&instant(value))
}

pub fn ser_instant_opt<S: Serializer>(
    value: &Option<DateTime<Utc>>,
    serializer: S,
) -> Result<S::Ok, S::Error> {
    match value {
        Some(value) => serializer.serialize_str(&instant(value)),
        None => serializer.serialize_none(),
    }
}

/// A value as JSON, for the bodies built by hand
pub fn to_value<T: Serialize>(value: &T) -> Value {
    serde_json::to_value(value).unwrap_or(Value::Null)
}

#[cfg(test)]
mod tests {
    use super::*;
    use chrono::TimeZone;

    #[test]
    fn instants_as_java() {
        let at = Utc.with_ymd_and_hms(2026, 10, 25, 2, 28, 28).unwrap();
        assert_eq!(instant(&at), "2026-10-25T02:28:28Z");
        assert_eq!(
            instant(&(at + chrono::Duration::milliseconds(480))),
            "2026-10-25T02:28:28.480Z"
        );
        assert_eq!(
            instant(&(at + chrono::Duration::microseconds(486_282))),
            "2026-10-25T02:28:28.486282Z"
        );
        assert_eq!(
            parse_instant("2026-10-25T02:28:28.486282Z")
                .map(|v| instant(&v))
                .unwrap(),
            "2026-10-25T02:28:28.486282Z"
        );
        assert_eq!(parse_instant("2026-10-24T23:28:28-03:00"), Some(at));
    }

    #[test]
    fn decimals_with_scale() {
        assert_eq!(decimal(&Decimal::new(125, 1), 2), "12.50");
        assert_eq!(decimal(&Decimal::new(0, 0), 4), "0.0000");
        assert_eq!(
            parse_decimal(&serde_json::json!("33.3334")),
            Some(Decimal::new(333334, 4))
        );
        assert_eq!(
            parse_decimal(&serde_json::from_str("10.10").unwrap()),
            Some(Decimal::new(1010, 2))
        );
        assert_eq!(parse_decimal(&serde_json::json!("abc")), None);
    }
}
