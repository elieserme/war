//! The data of a printed sale (04 §8): company, store, customer, items, payments and the
//! total in words, ready for the layout.

use crate::core::db::DbConn;
use crate::core::db::sql::*;
use crate::entities::company::{partner, store};
use crate::entities::global::company;
use rust_decimal::Decimal;
use rust_decimal::prelude::ToPrimitive;
use serde_json::{Value, json};
use uuid::Uuid;

use crate::core::problem::ApiResult;
use crate::stock::service::scale;

fn party(
    name: Option<String>,
    document: Option<String>,
    email: Option<String>,
    phone: Option<String>,
    address: Option<String>,
) -> Value {
    json!({"name": name, "document": document, "email": email, "phone": phone, "address": address})
}

type CompanyRow = (
    String,
    String,
    Option<String>,
    Option<String>,
    Option<String>,
    Option<String>,
    Option<String>,
    Option<String>,
    Option<String>,
);

pub async fn company_party(conn: &DbConn, company: &str) -> ApiResult<Value> {
    let row: Option<CompanyRow> = company::Entity::find_by_id(company)
        .select_only()
        .columns([
            company::Column::Id,
            company::Column::LegalName,
            company::Column::Email,
            company::Column::Phone,
            company::Column::Street,
            company::Column::Number,
            company::Column::District,
            company::Column::City,
            company::Column::State,
        ])
        .into_tuple()
        .one(conn)
        .await?;
    Ok(match row {
        Some((id, name, email, phone, street, number, district, city, state)) => party(
            Some(name),
            Some(id),
            email,
            phone,
            address(street, number, district, city, state),
        ),
        None => Value::Null,
    })
}

pub async fn store_party(conn: &DbConn, store: Option<Uuid>) -> ApiResult<Value> {
    let row: Option<(String, Option<String>)> =
        store::Entity::find_by_id(store.unwrap_or_default())
            .select_only()
            .columns([store::Column::Name, store::Column::Cnpj])
            .into_tuple()
            .one(conn)
            .await?;
    Ok(row.map_or(Value::Null, |(name, cnpj)| {
        party(Some(name), cnpj, None, None, None)
    }))
}

/// The partner's e-mail and phone, for the customer of the document
pub async fn contact(
    conn: &DbConn,
    partner: Option<Uuid>,
) -> ApiResult<(Option<String>, Option<String>)> {
    let Some(partner) = partner else {
        return Ok((None, None));
    };
    let row: Option<(Option<String>, Option<String>)> = partner::Entity::find_by_id(partner)
        .select_only()
        .columns([partner::Column::Email, partner::Column::Phone])
        .into_tuple()
        .one(conn)
        .await?;
    Ok(row.unwrap_or_default())
}

pub fn customer(
    name: Option<&str>,
    document: Option<&str>,
    contact: (Option<String>, Option<String>),
) -> Value {
    party(
        Some(name.unwrap_or("Consumidor final").to_string()),
        document.map(str::to_string),
        contact.0,
        contact.1,
        None,
    )
}

fn address(
    street: Option<String>,
    number: Option<String>,
    district: Option<String>,
    city: Option<String>,
    state: Option<String>,
) -> Option<String> {
    let mut parts = vec![];
    if let Some(street) = street {
        parts.push(match number {
            Some(number) => format!("{street}, {number}"),
            None => street,
        });
    }
    if let Some(district) = district {
        parts.push(district);
    }
    if let Some(city) = city {
        parts.push(match state {
            Some(state) => format!("{city}/{state}"),
            None => city,
        });
    }
    (!parts.is_empty()).then(|| parts.join(" — "))
}

const UNITS: [&str; 20] = [
    "zero",
    "um",
    "dois",
    "três",
    "quatro",
    "cinco",
    "seis",
    "sete",
    "oito",
    "nove",
    "dez",
    "onze",
    "doze",
    "treze",
    "quatorze",
    "quinze",
    "dezesseis",
    "dezessete",
    "dezoito",
    "dezenove",
];
const TENS: [&str; 10] = [
    "",
    "",
    "vinte",
    "trinta",
    "quarenta",
    "cinquenta",
    "sessenta",
    "setenta",
    "oitenta",
    "noventa",
];
const HUNDREDS: [&str; 10] = [
    "",
    "cento",
    "duzentos",
    "trezentos",
    "quatrocentos",
    "quinhentos",
    "seiscentos",
    "setecentos",
    "oitocentos",
    "novecentos",
];
const SCALES: [(&str, &str); 4] = [
    ("", ""),
    ("mil", "mil"),
    ("milhão", "milhões"),
    ("bilhão", "bilhões"),
];

/// "cento e oitenta reais e trinta e cinco centavos"
pub fn in_words(amount: Decimal) -> String {
    let value = scale(amount, 2);
    let reais = value.trunc().to_i64().unwrap_or_default();
    let centavos = ((value - value.trunc()) * Decimal::from(100))
        .to_i64()
        .unwrap_or_default();
    let mut words = String::new();
    if reais > 0 || centavos == 0 {
        words.push_str(&integer(reais));
        // "um milhão de reais", but "um milhão e cem reais"
        words.push_str(if reais == 1 {
            " real"
        } else if reais >= 1_000_000 && reais % 1_000_000 == 0 {
            " de reais"
        } else {
            " reais"
        });
    }
    if centavos > 0 {
        if !words.is_empty() {
            words.push_str(" e ");
        }
        words.push_str(&integer(centavos));
        words.push_str(if centavos == 1 {
            " centavo"
        } else {
            " centavos"
        });
    }
    words
}

pub fn integer(mut value: i64) -> String {
    if value == 0 {
        return UNITS[0].to_string();
    }
    let (mut groups, mut numbers): (Vec<Option<String>>, Vec<i64>) = (vec![], vec![]);
    let mut scale = 0;
    while value > 0 {
        let group = value % 1000;
        numbers.insert(0, group);
        if group == 0 {
            groups.insert(0, None);
        } else if scale == 1 && group == 1 {
            groups.insert(0, Some("mil".to_string()));
        } else {
            let name = match scale {
                0 => String::new(),
                _ if group == 1 => format!(" {}", SCALES[scale].0),
                _ => format!(" {}", SCALES[scale].1),
            };
            groups.insert(0, Some(format!("{}{name}", hundreds(group))));
        }
        scale += 1;
        value /= 1000;
    }
    let mut words = String::new();
    for (i, group) in groups.iter().enumerate() {
        let Some(group) = group else { continue };
        if !words.is_empty() {
            // "e" before the last group when it is below 100 or a round hundred
            let last = groups[i + 1..].iter().all(Option::is_none);
            let number = numbers[i];
            words.push_str(if last && (number < 100 || number % 100 == 0) {
                " e "
            } else {
                ", "
            });
        }
        words.push_str(group);
    }
    words
}

fn hundreds(value: i64) -> String {
    if value == 100 {
        return "cem".to_string();
    }
    let mut parts = vec![];
    if value >= 100 {
        parts.push(HUNDREDS[(value / 100) as usize].to_string());
    }
    let rest = (value % 100) as usize;
    if rest >= 20 {
        parts.push(if rest.is_multiple_of(10) {
            TENS[rest / 10].to_string()
        } else {
            format!("{} e {}", TENS[rest / 10], UNITS[rest % 10])
        });
    } else if rest > 0 {
        parts.push(UNITS[rest].to_string());
    }
    parts.join(" e ")
}

#[cfg(test)]
mod tests {
    use super::*;

    fn words(text: &str) -> String {
        in_words(text.parse().unwrap())
    }

    #[test]
    fn amounts_are_written_in_words() {
        assert_eq!(
            words("180.35"),
            "cento e oitenta reais e trinta e cinco centavos"
        );
        assert_eq!(words("1"), "um real");
        assert_eq!(words("0.01"), "um centavo");
        assert_eq!(words("0"), "zero reais");
        assert_eq!(words("1000000"), "um milhão de reais");
        assert_eq!(words("1000100"), "um milhão e cem reais");
        assert_eq!(
            words("2345.67"),
            "dois mil, trezentos e quarenta e cinco reais e sessenta e sete centavos"
        );
        assert_eq!(words("1200"), "mil e duzentos reais");
    }
}
