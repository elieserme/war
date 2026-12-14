use std::sync::Mutex;

use chrono::{DateTime, FixedOffset, NaiveDate, TimeZone, Timelike, Utc};
use rust_decimal::Decimal;
use uuid::Uuid;

/// Brasília / São Paulo timezone (UTC-3, no DST since 2019).
pub fn sao_paulo() -> FixedOffset {
    FixedOffset::west_opt(3 * 3600).expect("valid UTC-3 offset")
}

/// Current UTC timestamp truncated to microseconds (matching PostgreSQL `timestamptz`).
pub fn now_utc() -> DateTime<Utc> {
    let now = Utc::now();
    let micros = now.nanosecond() / 1_000 * 1_000;
    now.with_nanosecond(micros).unwrap_or(now)
}

/// Today's calendar date in São Paulo (UTC-3).
pub fn today_brt() -> NaiveDate {
    Utc::now().with_timezone(&sao_paulo()).date_naive()
}

/// Start of a São Paulo calendar day as UTC (`YYYY-MM-DD 03:00:00Z`).
pub fn start_of_day_brt(date: NaiveDate) -> DateTime<Utc> {
    let naive = date.and_hms_opt(3, 0, 0).expect("valid time");
    Utc.from_utc_datetime(&naive)
}

/// Calendar day of an instant in São Paulo.
pub fn local_date_brt(at: DateTime<Utc>) -> NaiveDate {
    at.with_timezone(&sao_paulo()).date_naive()
}

/// Monotonic UUIDv7 generator: guarantees strictly increasing UUIDs even within the same millisecond.
pub fn new_id() -> Uuid {
    static LAST: Mutex<[u8; 16]> = Mutex::new([0u8; 16]);
    let mut guard = LAST.lock().expect("uuid mutex poisoned");
    let mut bytes = *Uuid::now_v7().as_bytes();
    if bytes <= *guard {
        bytes = increment_v7(*guard);
    }
    *guard = bytes;
    Uuid::from_bytes(bytes)
}

fn increment_v7(mut b: [u8; 16]) -> [u8; 16] {
    let mut high = u64::from_be_bytes(b[..8].try_into().unwrap());
    let mut low = u64::from_be_bytes(b[8..].try_into().unwrap());
    low = low.wrapping_add(1);
    if (low & 0x3FFF_FFFF_FFFF_FFFF) == 0 {
        high = high.wrapping_add(1);
        low = 0x8000_0000_0000_0000;
    }
    b[..8].copy_from_slice(&high.to_be_bytes());
    b[8..].copy_from_slice(&low.to_be_bytes());
    b
}

/// Checks RFC 9562 UUID version 7 and RFC 4122 variant.
pub fn is_v7(id: Uuid) -> bool {
    id.get_version_num() == 7 && id.get_variant() == uuid::Variant::RFC4122
}

/// Formats a decimal as Brazilian reais: `"R$ 1.234,56"` or `"-R$ 1.234,56"`.
pub fn format_brl(value: Decimal) -> String {
    let rounded = value.round_dp(2);
    let neg = rounded.is_sign_negative() && !rounded.is_zero();
    let abs = rounded.abs();
    let fixed = format!("{abs:.2}");
    let (whole, cents) = fixed.split_once('.').unwrap_or((&fixed, "00"));
    let mut out = String::with_capacity(whole.len() + whole.len() / 3 + 8);
    if neg {
        out.push('-');
    }
    out.push_str("R$ ");
    for (i, ch) in whole.chars().enumerate() {
        if i > 0 && (whole.len() - i) % 3 == 0 {
            out.push('.');
        }
        out.push(ch);
    }
    out.push(',');
    out.push_str(cents);
    out
}

/// Strips non-digit characters. Returns `None` if empty.
pub fn only_digits(input: &str) -> Option<String> {
    let d: String = input.chars().filter(|c| c.is_ascii_digit()).collect();
    if d.is_empty() { None } else { Some(d) }
}

/// Normalizes an alphanumeric CNPJ (IN RFB 2.229/2024): uppercase ASCII letters + digits only.
pub fn normalize_cnpj(input: &str) -> String {
    input
        .chars()
        .filter(|c| c.is_ascii_alphanumeric())
        .map(|c| c.to_ascii_uppercase())
        .collect()
}

/// Validates both classic numeric CNPJs and 2026 alphanumeric CNPJs (`[0-9A-Z]{12}[0-9]{2}`).
pub fn is_valid_cnpj(input: &str) -> bool {
    let s = normalize_cnpj(input);
    let b = s.as_bytes();
    if b.len() != 14 {
        return false;
    }
    if !b[..12].iter().all(|c| c.is_ascii_digit() || c.is_ascii_uppercase())
        || !b[12..].iter().all(|c| c.is_ascii_digit())
    {
        return false;
    }
    if b.iter().all(|&c| c == b[0]) {
        return false;
    }
    let val = |c: u8| -> u32 { (c - b'0') as u32 };
    let check = |len: usize, weights: &[u32]| -> u32 {
        let sum: u32 = b[..len]
            .iter()
            .zip(weights.iter())
            .map(|(&c, &w)| val(c) * w)
            .sum();
        let rem = sum % 11;
        if rem < 2 { 0 } else { 11 - rem }
    };
    let d1 = check(12, &[5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]);
    let d2 = check(13, &[6, 5, 4, 3, 2, 9, 8, 7, 6, 5, 4, 3, 2]);
    d1 == val(b[12]) && d2 == val(b[13])
}

/// Validates a Brazilian CPF (11 digits + mod-11 check digits).
pub fn is_valid_cpf(input: &str) -> bool {
    let Some(s) = only_digits(input) else {
        return false;
    };
    let b = s.as_bytes();
    if b.len() != 11 || b.iter().all(|&c| c == b[0]) {
        return false;
    }
    let digit = |len: usize| -> u32 {
        let sum: u32 = b[..len]
            .iter()
            .enumerate()
            .map(|(i, &c)| ((c - b'0') as u32) * ((len + 1 - i) as u32))
            .sum();
        let rem = (sum * 10) % 11;
        if rem == 10 { 0 } else { rem }
    };
    digit(9) == (b[9] - b'0') as u32 && digit(10) == (b[10] - b'0') as u32
}

pub fn is_valid_zip_code(digits: &str) -> bool {
    digits.len() == 8 && digits.bytes().all(|b| b.is_ascii_digit())
}

pub const BRAZILIAN_STATES: &[&str] = &[
    "AC", "AL", "AP", "AM", "BA", "CE", "DF", "ES", "GO", "MA", "MT", "MS", "MG", "PA", "PB",
    "PR", "PE", "PI", "RJ", "RN", "RS", "RO", "RR", "SC", "SP", "SE", "TO",
];

pub fn is_valid_state(uf: &str) -> bool {
    BRAZILIAN_STATES.contains(&uf)
}

pub fn normalize_email(email: &str) -> String {
    email.trim().to_ascii_lowercase()
}

pub fn is_valid_email(email: &str) -> bool {
    let trimmed = email.trim();
    if trimmed.is_empty() || trimmed.len() > 255 || trimmed.contains(char::is_whitespace) {
        return false;
    }
    let Some((local, domain)) = trimmed.split_once('@') else {
        return false;
    };
    !local.is_empty()
        && !domain.is_empty()
        && !domain.contains('@')
        && domain.contains('.')
        && !domain.starts_with('.')
        && !domain.ends_with('.')
}

/// Validates GTIN-8, GTIN-12 (UPC), GTIN-13 (EAN-13), or GTIN-14 barcodes via GS1 check digit.
pub fn is_valid_gtin(code: &str) -> bool {
    let b = code.as_bytes();
    if !matches!(b.len(), 8 | 12 | 13 | 14) || !b.iter().all(u8::is_ascii_digit) {
        return false;
    }
    let body = &b[..b.len() - 1];
    let check = (b[b.len() - 1] - b'0') as u32;
    let sum: u32 = body
        .iter()
        .rev()
        .enumerate()
        .map(|(i, &c)| {
            let d = (c - b'0') as u32;
            if i % 2 == 0 { d * 3 } else { d }
        })
        .sum();
    ((10 - (sum % 10)) % 10) == check
}

/// Builds a lowercase ASCII URL slug from Portuguese text (`"Peças e Acessórios"` -> `"pecas-e-acessorios"`).
pub fn slugify(text: &str) -> String {
    let folded: String = text
        .to_lowercase()
        .chars()
        .map(|c| match c {
            'á' | 'à' | 'â' | 'ã' | 'ä' | 'å' => 'a',
            'é' | 'è' | 'ê' | 'ë' => 'e',
            'í' | 'ì' | 'î' | 'ï' => 'i',
            'ó' | 'ò' | 'ô' | 'õ' | 'ö' => 'o',
            'ú' | 'ù' | 'û' | 'ü' => 'u',
            'ç' => 'c',
            'ñ' => 'n',
            'ý' | 'ÿ' => 'y',
            other => other,
        })
        .collect();
    let mut parts = Vec::new();
    let mut cur = String::new();
    for ch in folded.chars() {
        if ch.is_ascii_lowercase() || ch.is_ascii_digit() {
            cur.push(ch);
        } else if !cur.is_empty() {
            parts.push(std::mem::take(&mut cur));
        }
    }
    if !cur.is_empty() {
        parts.push(cur);
    }
    parts.join("-")
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::str::FromStr;

    #[test]
    fn monotonic_uuid_v7() {
        let a = new_id();
        let b = new_id();
        assert!(is_v7(a));
        assert!(is_v7(b));
        assert!(b > a);
    }

    #[test]
    fn validates_cpf_and_alphanumeric_cnpj() {
        assert!(is_valid_cnpj("11.222.333/0001-81"));
        assert!(is_valid_cnpj("12ABC34501DE35"));
        assert!(!is_valid_cnpj("00000000000000"));
        assert!(is_valid_cpf("52998224725"));
        assert!(!is_valid_cpf("11111111111"));
    }

    #[test]
    fn formats_brl() {
        assert_eq!(format_brl(Decimal::from_str("1234.5").unwrap()), "R$ 1.234,50");
        assert_eq!(format_brl(Decimal::from_str("-1234.56").unwrap()), "-R$ 1.234,56");
        assert_eq!(format_brl(Decimal::from_str("-0.004").unwrap()), "R$ 0,00");
    }
}
