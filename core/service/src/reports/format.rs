//! The values as Brazil writes them: R$ 1.234,56 in the PDF, a decimal comma and dd/MM/yyyy
//! in the CSV (as a spreadsheet in pt-BR opens them)

use chrono::{FixedOffset, NaiveDate};
use rust_decimal::Decimal;

use super::{Cell, Type};
use crate::stock::scale;

/// 1234567.891 → "1.234.567,891" with the places given (rounded half away from zero)
pub fn grouped(value: Decimal, places: u32, trim: bool) -> String {
    let rounded = scale(value, places);
    let text = format!("{:.*}", places as usize, rounded.abs());
    let (integer, fraction) = text.split_once('.').unwrap_or((&text, ""));
    let mut out = String::new();
    if rounded.is_sign_negative() && !rounded.is_zero() {
        out.push('-');
    }
    for (i, c) in integer.chars().enumerate() {
        if i > 0 && (integer.len() - i) % 3 == 0 {
            out.push('.');
        }
        out.push(c);
    }
    let fraction = if trim { fraction.trim_end_matches('0') } else { fraction };
    if !fraction.is_empty() {
        out.push(',');
        out.push_str(fraction);
    }
    out
}

/// R$ 1.234,56, for the lines of text of the reports
pub fn brl(value: Decimal) -> String {
    format!("R$ {}", grouped(value, 2, false))
}

/// 12.345.678/0001-95 (also the alphanumeric CNPJ)
pub fn cnpj(value: &str) -> String {
    if value.len() != 14 || !value.is_ascii() {
        return value.to_string();
    }
    format!("{}.{}.{}/{}-{}", &value[..2], &value[2..5], &value[5..8], &value[8..12], &value[12..])
}

pub fn day(date: NaiveDate) -> String {
    date.format("%d/%m/%Y").to_string()
}

fn sao_paulo() -> FixedOffset {
    FixedOffset::west_opt(3 * 3600).expect("offset")
}

/// The text of a value in the CSV
pub fn cell_text(value: &Cell) -> String {
    match value {
        Cell::Null => String::new(),
        Cell::Text(s) => s.clone(),
        Cell::Int(n) => n.to_string(),
        Cell::Dec(d) => d.to_string().replace('.', ","),
        Cell::Date(d) => day(*d),
        Cell::Instant(i) => i.with_timezone(&sao_paulo()).format("%d/%m/%Y %H:%M").to_string(),
        Cell::Uuid(u) => u.to_string(),
        Cell::Bool(true) => "Sim".into(),
        Cell::Bool(false) => "Não".into(),
    }
}

/// A number in a PDF cell: R$ #,##0.00, #,##0.00%, #,##0 and #,##0.###
pub fn number(value: Decimal, kind: Type) -> String {
    match kind {
        Type::Money => brl(value),
        Type::Percent => format!("{}%", grouped(value, 2, false)),
        Type::Integer => grouped(value, 0, false),
        _ => grouped(value, 3, true),
    }
}

/// The value in a PDF cell
pub fn cell(value: &Cell, kind: Type) -> String {
    match value {
        Cell::Dec(d) => number(*d, kind),
        Cell::Int(n) => grouped(Decimal::from(*n), 0, false),
        other => cell_text(other),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn d(text: &str) -> Decimal {
        text.parse().unwrap()
    }

    #[test]
    fn values_are_formatted_as_in_brazil() {
        assert_eq!(brl(d("1234.5")), "R$ 1.234,50");
        assert_eq!(brl(d("-0.004")), "R$ 0,00");
        assert_eq!(brl(d("-1234567.891")), "R$ -1.234.567,89");
        assert_eq!(cell(&Cell::Dec(d("12.5000")), Type::Quantity), "12,5");
        assert_eq!(cell(&Cell::Dec(d("33.333")), Type::Percent), "33,33%");
        assert_eq!(cell(&Cell::Int(12345), Type::Integer), "12.345");
        assert_eq!(cell_text(&Cell::Dec(d("1234.50"))), "1234,50");
        assert_eq!(cnpj("12345678000195"), "12.345.678/0001-95");
    }
}
