//! The Brazilian documents: the CNPJ (alphanumeric since 2026), which is also the tenant id

pub const STATES: [&str; 27] = [
    "AC", "AL", "AP", "AM", "BA", "CE", "DF", "ES", "GO", "MA", "MT", "MS", "MG", "PA", "PB", "PR", "PE", "PI", "RJ", "RN",
    "RS", "RO", "RR", "SC", "SP", "SE", "TO",
];

/// `[0-9A-Z]{12}[0-9]{2}`: the shape of a tenant id
pub fn is_tenant_id(id: &str) -> bool {
    let b = id.as_bytes();
    b.len() == 14
        && b[..12].iter().all(|c| c.is_ascii_digit() || c.is_ascii_uppercase())
        && b[12..].iter().all(u8::is_ascii_digit)
}

/// The letters and digits of a CNPJ, in upper case
pub fn normalize_cnpj(cnpj: &str) -> String {
    cnpj.chars().filter(char::is_ascii_alphanumeric).map(|c| c.to_ascii_uppercase()).collect()
}

pub fn only_digits(value: &str) -> String {
    value.chars().filter(char::is_ascii_digit).collect()
}

pub fn is_valid_cnpj(cnpj: &str) -> bool {
    let b = cnpj.as_bytes();
    if !is_tenant_id(cnpj) || b.iter().all(|c| *c == b[0]) {
        return false;
    }
    digit(b, 12) == b[12] - b'0' && digit(b, 13) == b[13] - b'0'
}

/// The check digit of the first `length` characters (a letter counts as its ASCII code - 48)
fn digit(b: &[u8], length: usize) -> u8 {
    let (mut sum, mut weight) = (0u32, length as u32 - 7);
    for c in &b[..length] {
        sum += (*c - b'0') as u32 * weight;
        weight = if weight == 2 { 9 } else { weight - 1 };
    }
    let rest = sum % 11;
    if rest >= 2 { (11 - rest) as u8 } else { 0 }
}

/// A CNPJ with its two check digits, from the 12 first characters
pub fn with_digits(base12: &str) -> String {
    let mut value = base12.to_ascii_uppercase();
    for _ in 0..2 {
        let d = digit(value.as_bytes(), value.len());
        value.push((b'0' + d) as char);
    }
    value
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cnpjs() {
        assert!(is_valid_cnpj("11222333000181"));
        assert!(!is_valid_cnpj("11222333000182"));
        assert!(!is_valid_cnpj("11111111111111"));
        assert_eq!(normalize_cnpj("11.222.333/0001-81"), "11222333000181");
        assert_eq!(with_digits("112223330001"), "11222333000181");
        let alpha = with_digits("12ABC34501DE");
        assert!(is_valid_cnpj(&alpha) && is_tenant_id(&alpha));
    }
}
