use rust_decimal::Decimal;
use rust_decimal::prelude::ToPrimitive;
use serde::Serialize;
use sqlx::{FromRow, PgConnection};
use utoipa::ToSchema;
use uuid::Uuid;

use crate::core::error::AppResult;

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PrintPartyView {
    pub name: String,
    pub document: Option<String>,
    pub email: Option<String>,
    pub phone: Option<String>,
    pub address: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub opening_hours: Option<String>,
}

fn format_short_address(
    street: Option<&str>,
    number: Option<&str>,
    district: Option<&str>,
    city: Option<&str>,
    state: Option<&str>,
) -> Option<String> {
    let mut parts = Vec::new();
    if let Some(st) = street {
        if let Some(num) = number {
            parts.push(format!("{st}, {num}"));
        } else {
            parts.push(st.to_string());
        }
    }
    if let Some(d) = district {
        parts.push(d.to_string());
    }
    if let Some(c) = city {
        if let Some(uf) = state {
            parts.push(format!("{c}/{uf}"));
        } else {
            parts.push(c.to_string());
        }
    }
    if parts.is_empty() {
        None
    } else {
        Some(parts.join(" — "))
    }
}

#[derive(FromRow)]
struct CompanyPartyRow {
    id: String,
    legal_name: String,
    email: Option<String>,
    phone: Option<String>,
    street: Option<String>,
    number: Option<String>,
    district: Option<String>,
    city: Option<String>,
    state: Option<String>,
}

pub async fn company_party(
    conn: &mut PgConnection,
    company_id: &str,
) -> AppResult<Option<PrintPartyView>> {
    let row: Option<CompanyPartyRow> = sqlx::query_as(
        r#"
        SELECT id, legal_name, email, phone, street, number, district, city, state
        FROM public.company WHERE id = $1
        "#,
    )
    .bind(company_id)
    .fetch_optional(&mut *conn)
    .await?;

    Ok(row.map(|c| PrintPartyView {
        name: c.legal_name,
        document: Some(c.id),
        email: c.email,
        phone: c.phone,
        address: format_short_address(
            c.street.as_deref(),
            c.number.as_deref(),
            c.district.as_deref(),
            c.city.as_deref(),
            c.state.as_deref(),
        ),
        opening_hours: None,
    }))
}

#[derive(FromRow)]
struct StorePartyRow {
    name: String,
    cnpj: Option<String>,
    opening_hours: Option<String>,
    email: Option<String>,
    phone: Option<String>,
    street: Option<String>,
    number: Option<String>,
    district: Option<String>,
    city: Option<String>,
    state: Option<String>,
}

pub async fn store_party(
    conn: &mut PgConnection,
    tenant: &str,
    store_id: Option<Uuid>,
) -> AppResult<Option<PrintPartyView>> {
    let Some(sid) = store_id else {
        return Ok(None);
    };
    let row: Option<StorePartyRow> = sqlx::query_as(
        r#"
        SELECT name, cnpj, opening_hours, email, phone, street, number, district, city, state
        FROM public.store WHERE tenant_id = $1 AND id = $2
        "#,
    )
    .bind(tenant)
    .bind(sid)
    .fetch_optional(&mut *conn)
    .await?;

    Ok(row.map(|s| {
        let addr = if s.street.is_some() || s.city.is_some() {
            format_short_address(
                s.street.as_deref(),
                s.number.as_deref(),
                s.district.as_deref(),
                s.city.as_deref(),
                s.state.as_deref(),
            )
        } else {
            None
        };
        PrintPartyView {
            name: s.name,
            document: s.cnpj,
            email: s.email,
            phone: s.phone,
            address: addr,
            opening_hours: s.opening_hours,
        }
    }))
}

#[derive(FromRow)]
struct PartnerPartyRow {
    name: String,
    document: Option<String>,
    email: Option<String>,
    phone: Option<String>,
    street: Option<String>,
    number: Option<String>,
    district: Option<String>,
    city: Option<String>,
    state: Option<String>,
}

pub async fn partner_party(
    conn: &mut PgConnection,
    tenant: &str,
    partner_id: Option<Uuid>,
) -> AppResult<Option<PrintPartyView>> {
    let Some(pid) = partner_id else {
        return Ok(None);
    };
    let row: Option<PartnerPartyRow> = sqlx::query_as(
        r#"
        SELECT p.name, p.document, p.email, p.phone, a.street, a.number, a.district, a.city, a.state
        FROM public.partner p
        LEFT JOIN LATERAL (
            SELECT street, number, district, city, state
            FROM public.partner_address
            WHERE tenant_id = p.tenant_id AND partner_id = p.id
            ORDER BY is_default DESC, (kind = 'main') DESC, created_at
            LIMIT 1
        ) a ON true
        WHERE p.tenant_id = $1 AND p.id = $2
        "#,
    )
    .bind(tenant)
    .bind(pid)
    .fetch_optional(&mut *conn)
    .await?;

    Ok(row.map(|p| PrintPartyView {
        name: p.name,
        document: p.document,
        email: p.email,
        phone: p.phone,
        address: format_short_address(
            p.street.as_deref(),
            p.number.as_deref(),
            p.district.as_deref(),
            p.city.as_deref(),
            p.state.as_deref(),
        ),
        opening_hours: None,
    }))
}

pub async fn partner_contact(
    conn: &mut PgConnection,
    tenant: &str,
    partner_id: Option<Uuid>,
) -> AppResult<(Option<String>, Option<String>)> {
    let Some(pid) = partner_id else {
        return Ok((None, None));
    };
    let row: Option<(Option<String>, Option<String>)> = sqlx::query_as(
        "SELECT email, phone FROM public.partner WHERE tenant_id = $1 AND id = $2",
    )
    .bind(tenant)
    .bind(pid)
    .fetch_optional(&mut *conn)
    .await?;
    Ok(row.unwrap_or((None, None)))
}

pub fn customer_party(
    name: Option<&str>,
    document: Option<&str>,
    email: Option<String>,
    phone: Option<String>,
) -> PrintPartyView {
    let resolved_name = name
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .unwrap_or("Consumidor final")
        .to_string();
    let doc = document
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(ToOwned::to_owned);
    PrintPartyView {
        name: resolved_name,
        document: doc,
        email,
        phone,
        address: None,
        opening_hours: None,
    }
}

const UNITS: &[&str] = &[
    "zero", "um", "dois", "três", "quatro", "cinco", "seis", "sete", "oito", "nove", "dez",
    "onze", "doze", "treze", "quatorze", "quinze", "dezesseis", "dezessete", "dezoito", "dezenove",
];
const TENS: &[&str] = &[
    "", "", "vinte", "trinta", "quarenta", "cinquenta", "sessenta", "setenta", "oitenta", "noventa",
];
const HUNDREDS: &[&str] = &[
    "", "cento", "duzentos", "trezentos", "quatrocentos", "quinhentos", "seiscentos", "setecentos",
    "oitocentos", "novecentos",
];
const SCALES: &[(&str, &str)] = &[
    ("", ""),
    ("mil", "mil"),
    ("milhão", "milhões"),
    ("bilhão", "bilhões"),
    ("trilhão", "trilhões"),
    ("quatrilhão", "quatrilhões"),
    ("quintilhão", "quintilhões"),
];

/// Formats a monetary amount in Brazilian Portuguese words (`"cento e oitenta reais e trinta e cinco centavos"`).
pub fn in_words(amount: Decimal) -> String {
    let value = amount.round_dp(2);
    let reais = value.trunc().to_i64().unwrap_or(0);
    let centavos = ((value - value.trunc()) * Decimal::from(100))
        .round_dp(0)
        .to_i64()
        .unwrap_or(0)
        .abs();

    let mut words = String::new();
    if reais > 0 || centavos == 0 {
        words.push_str(&integer_in_words(reais));
        if reais == 1 {
            words.push_str(" real");
        } else if reais >= 1_000_000 && reais % 1_000_000 == 0 {
            words.push_str(" de reais");
        } else {
            words.push_str(" reais");
        }
    }
    if centavos > 0 {
        if !words.is_empty() {
            words.push_str(" e ");
        }
        words.push_str(&integer_in_words(centavos));
        if centavos == 1 {
            words.push_str(" centavo");
        } else {
            words.push_str(" centavos");
        }
    }
    words
}

pub fn integer_in_words(mut value: i64) -> String {
    if value == 0 {
        return UNITS[0].to_string();
    }
    if value < 0 {
        if value == i64::MIN {
            return value.to_string();
        }
        return format!("menos {}", integer_in_words(-value));
    }

    let mut groups: Vec<Option<String>> = Vec::new();
    let mut numbers: Vec<i64> = Vec::new();
    let mut scale = 0usize;
    while value > 0 {
        let group = value % 1000;
        numbers.push(group);
        let text = if group == 0 {
            None
        } else if scale == 1 && group == 1 {
            Some("mil".to_string())
        } else {
            let suffix = if scale > 0 {
                let (sing, plur) = SCALES[scale];
                if group == 1 {
                    format!(" {sing}")
                } else {
                    format!(" {plur}")
                }
            } else {
                String::new()
            };
            Some(format!("{}{suffix}", hundreds_of(group)))
        };
        groups.push(text);
        value /= 1000;
        scale += 1;
    }
    groups.reverse();
    numbers.reverse();

    let mut out = String::new();
    for (i, group) in groups.iter().enumerate() {
        let Some(text) = group else {
            continue;
        };
        if !out.is_empty() {
            let is_last = groups[i + 1..].iter().all(Option::is_none);
            let n = numbers[i];
            if is_last && (n < 100 || n % 100 == 0) {
                out.push_str(" e ");
            } else {
                out.push_str(", ");
            }
        }
        out.push_str(text);
    }
    out
}

fn hundreds_of(value: i64) -> String {
    if value == 100 {
        return "cem".to_string();
    }
    let mut parts = Vec::new();
    if value >= 100 {
        parts.push(HUNDREDS[(value / 100) as usize].to_string());
    }
    let rest = value % 100;
    if rest >= 20 && rest % 10 == 0 {
        parts.push(TENS[(rest / 10) as usize].to_string());
    } else if rest >= 20 {
        parts.push(format!(
            "{} e {}",
            TENS[(rest / 10) as usize],
            UNITS[(rest % 10) as usize]
        ));
    } else if rest > 0 {
        parts.push(UNITS[rest as usize].to_string());
    }
    parts.join(" e ")
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::str::FromStr;

    #[test]
    fn money_in_words_pt_br() {
        assert_eq!(in_words(Decimal::from_str("0.00").unwrap()), "zero reais");
        assert_eq!(in_words(Decimal::from_str("1.00").unwrap()), "um real");
        assert_eq!(
            in_words(Decimal::from_str("180.35").unwrap()),
            "cento e oitenta reais e trinta e cinco centavos"
        );
        assert_eq!(
            in_words(Decimal::from_str("1000000.00").unwrap()),
            "um milhão de reais"
        );
        assert_eq!(
            in_words(Decimal::from_str("1000100.00").unwrap()),
            "um milhão e cem reais"
        );
        assert_eq!(
            in_words(Decimal::from_str("3500.01").unwrap()),
            "três mil e quinhentos reais e um centavo"
        );
    }
}
