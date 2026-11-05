//! Brazilian documents and codes checked by the registers (04 §11.7): CPF, CNPJ (numeric or
//! alphanumeric), GTIN, UF and CEP. Values are compared without punctuation.

pub const STATES: [&str; 27] = [
    "AC", "AL", "AP", "AM", "BA", "CE", "DF", "ES", "GO", "MA", "MT", "MS", "MG", "PA", "PB", "PR",
    "PE", "PI", "RJ", "RN", "RS", "RO", "RR", "SC", "SP", "SE", "TO",
];

/// 12.ABC.345/01DE-35 -> 12ABC34501DE35
pub fn normalize_cnpj(cnpj: &str) -> String {
    cnpj.chars()
        .filter(char::is_ascii_alphanumeric)
        .map(|c| c.to_ascii_uppercase())
        .collect()
}

/// 123.456.789-09 -> 12345678909; letters are kept for the alphanumeric CNPJ; blank is None
pub fn digits(value: &str) -> Option<String> {
    if value.trim().is_empty() {
        None
    } else {
        Some(normalize_cnpj(value))
    }
}

pub fn only_digits(value: &str) -> Option<String> {
    let digits: String = value.chars().filter(char::is_ascii_digit).collect();
    if value.trim().is_empty() {
        None
    } else {
        Some(digits)
    }
}

fn all_same(text: &str) -> bool {
    let first = text.as_bytes()[0];
    text.bytes().all(|b| b == first)
}

pub fn is_valid_cnpj(cnpj: &str) -> bool {
    let bytes = cnpj.as_bytes();
    let shape = bytes.len() == 14
        && bytes[..12]
            .iter()
            .all(|b| b.is_ascii_digit() || b.is_ascii_uppercase())
        && bytes[12..].iter().all(u8::is_ascii_digit);
    if !shape || all_same(cnpj) {
        return false;
    }
    cnpj_digit(bytes, 12) == (bytes[12] - b'0') as i32
        && cnpj_digit(bytes, 13) == (bytes[13] - b'0') as i32
}

// The value of a character is its code minus '0', so letters count as 17 (A) and up
fn cnpj_digit(cnpj: &[u8], length: usize) -> i32 {
    let mut sum = 0;
    let mut weight = length as i32 - 7;
    for b in &cnpj[..length] {
        sum += (*b as i32 - b'0' as i32) * weight;
        weight = if weight == 2 { 9 } else { weight - 1 };
    }
    let rest = sum % 11;
    if rest < 2 { 0 } else { 11 - rest }
}

pub fn is_valid_cpf(cpf: &str) -> bool {
    let bytes = cpf.as_bytes();
    if bytes.len() != 11 || !bytes.iter().all(u8::is_ascii_digit) || all_same(cpf) {
        return false;
    }
    let digit = |length: usize| {
        let sum: i32 = bytes[..length]
            .iter()
            .enumerate()
            .map(|(i, b)| (*b - b'0') as i32 * (length as i32 + 1 - i as i32))
            .sum();
        let rest = sum * 10 % 11;
        if rest == 10 { 0 } else { rest }
    };
    digit(9) == (bytes[9] - b'0') as i32 && digit(10) == (bytes[10] - b'0') as i32
}

/// GTIN-8, 12, 13 or 14 with its check digit
pub fn is_valid_gtin(gtin: &str) -> bool {
    let bytes = gtin.as_bytes();
    if !matches!(bytes.len(), 8 | 12..=14) || !bytes.iter().all(u8::is_ascii_digit) {
        return false;
    }
    let mut sum = 0;
    let mut weight = 3;
    for b in bytes[..bytes.len() - 1].iter().rev() {
        sum += (*b - b'0') as i32 * weight;
        weight = 4 - weight;
    }
    (10 - sum % 10) % 10 == (bytes[bytes.len() - 1] - b'0') as i32
}

pub fn is_valid_state(state: &str) -> bool {
    STATES.contains(&state)
}

pub fn is_valid_zip_code(zip: &str) -> bool {
    zip.len() == 8 && zip.bytes().all(|b| b.is_ascii_digit())
}

pub fn normalize_email(email: &str) -> String {
    email.trim().to_lowercase()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn cnpjs() {
        assert!(is_valid_cnpj("11222333000181"));
        assert!(!is_valid_cnpj("11222333000182"));
        assert!(!is_valid_cnpj("11111111111111"));
        // The alphanumeric CNPJ of the examples of the Receita Federal
        assert!(is_valid_cnpj(&normalize_cnpj("12.ABC.345/01DE-35")));
    }

    #[test]
    fn cpfs_and_gtins() {
        assert!(is_valid_cpf("52998224725"));
        assert!(!is_valid_cpf("52998224724"));
        assert!(is_valid_gtin("7891234567895"));
        assert!(!is_valid_gtin("7891234567890"));
    }
}
