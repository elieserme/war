//! The generic filters of the lists (CustomBaseResource):
//! - ?name=RED (equals) or ?name:op=value, op one of eq, ne, contains, ncontains,
//!   startswith, endswith, in (repeat the parameter per value), null and nnull (both ignore
//!   the value and treat "" as null). Text comparisons ignore case.
//! - Boolean, UUID, number and date fields take eq, ne, in, null and nnull, and numbers
//!   and dates also gt, gte, lt and lte (?salePrice:gte=10).
//! - ?q=text searches the given fields, ignoring case; ?sort=name,-rgb orders, then by id.

use chrono::{DateTime, NaiveDate, Utc};
use rust_decimal::Decimal;
use sqlx::{Postgres, QueryBuilder};
use uuid::Uuid;

use super::json;
use super::model::{Kind, parse_uuid};
use super::problem::Problem;

pub const RESERVED: [&str; 4] = ["page", "size", "sort", "q"];

/// A column a filter or sort may name, by its JSON name
#[derive(Clone, Debug)]
pub struct Column {
    pub name: String,
    pub sql: String,
    pub kind: Kind,
    pub nullable: bool,
}

impl Column {
    pub fn new(name: &str, sql: &str, kind: Kind, nullable: bool) -> Column {
        Column {
            name: name.into(),
            sql: sql.into(),
            kind,
            nullable,
        }
    }
}

// Not '\\': some databases read a backslash inside a string literal as an escape
pub fn escape_like(value: &str) -> String {
    value
        .replace('!', "!!")
        .replace('%', "!%")
        .replace('_', "!_")
}

fn invalid(key: &str) -> Problem {
    Problem::bad_request(format!("Filtro inválido: '{key}'."))
}

fn bad_value(key: &str, value: &str) -> Problem {
    Problem::bad_request(format!("Valor inválido no filtro '{key}': '{value}'."))
}

/// The parameters by key, in the order they first appear
fn grouped(params: &[(String, String)]) -> Vec<(&str, Vec<&str>)> {
    let mut groups: Vec<(&str, Vec<&str>)> = vec![];
    for (key, value) in params {
        match groups.iter_mut().find(|(k, _)| k == key) {
            Some((_, values)) => values.push(value),
            None => groups.push((key, vec![value])),
        }
    }
    groups
}

/// Adds " and ..." conditions of the filters of params to a query whose where clause is open
pub fn apply(
    query: &mut QueryBuilder<Postgres>,
    columns: &[Column],
    params: &[(String, String)],
    extra: &[&str],
    search: &[&str],
) -> Result<(), Problem> {
    for (key, values) in grouped(params) {
        if RESERVED.contains(&key) || extra.contains(&key) {
            continue;
        }
        let (name, op) = key.split_once(':').unwrap_or((key, "eq"));
        let column = columns
            .iter()
            .find(|c| c.name == name && !c.kind.is_list())
            .ok_or_else(|| invalid(key))?;
        if column.kind == Kind::Text {
            text(query, column, op, &values, key)?;
        } else {
            value(query, column, op, &values, key)?;
        }
    }
    if let Some(q) = params.iter().find(|(k, _)| k == "q").map(|(_, v)| v.trim())
        && !q.is_empty()
        && !search.is_empty()
    {
        let pattern = format!("%{}%", escape_like(&q.to_lowercase()));
        query.push(" and (");
        for (i, sql) in search.iter().enumerate() {
            if i > 0 {
                query.push(" or ");
            }
            query
                .push(format!("lower({sql}) like "))
                .push_bind(pattern.clone())
                .push(" escape '!'");
        }
        query.push(")");
    }
    Ok(())
}

fn text(
    query: &mut QueryBuilder<Postgres>,
    column: &Column,
    op: &str,
    values: &[&str],
    key: &str,
) -> Result<(), Problem> {
    let sql = &column.sql;
    match op {
        "null" => {
            query.push(format!(" and ({sql} is null or {sql} = '')"));
            return Ok(());
        }
        "nnull" => {
            query.push(format!(" and ({sql} is not null and {sql} <> '')"));
            return Ok(());
        }
        "in" => {
            let list: Vec<String> = values.iter().map(|v| v.to_lowercase()).collect();
            query
                .push(format!(" and lower({sql}) = any("))
                .push_bind(list)
                .push(")");
            return Ok(());
        }
        "eq" | "ne" | "contains" | "ncontains" | "startswith" | "endswith" => {}
        _ => return Err(invalid(key)),
    }
    for value in values {
        let lower = value.to_lowercase();
        let escaped = escape_like(&lower);
        match op {
            "eq" => query.push(format!(" and lower({sql}) = ")).push_bind(lower),
            "ne" => query
                .push(format!(" and ({sql} is null or lower({sql}) <> "))
                .push_bind(lower)
                .push(")"),
            "contains" => query
                .push(format!(" and lower({sql}) like "))
                .push_bind(format!("%{escaped}%"))
                .push(" escape '!'"),
            "ncontains" => query
                .push(format!(" and ({sql} is null or lower({sql}) not like "))
                .push_bind(format!("%{escaped}%"))
                .push(" escape '!')"),
            "startswith" => query
                .push(format!(" and lower({sql}) like "))
                .push_bind(format!("{escaped}%"))
                .push(" escape '!'"),
            _ => query
                .push(format!(" and lower({sql}) like "))
                .push_bind(format!("%{escaped}"))
                .push(" escape '!'"),
        };
    }
    Ok(())
}

enum Typed {
    Bool(bool),
    Uuid(Uuid),
    Int(i64),
    Decimal(Decimal),
    Date(NaiveDate),
    Instant(DateTime<Utc>),
}

fn parse(kind: Kind, value: &str, key: &str) -> Result<Typed, Problem> {
    let parsed = match kind {
        Kind::Bool => match value.to_ascii_lowercase().as_str() {
            "true" => Some(Typed::Bool(true)),
            "false" => Some(Typed::Bool(false)),
            _ => None,
        },
        Kind::Uuid => parse_uuid(value)
            .or_else(|| Uuid::parse_str(value).ok())
            .map(Typed::Uuid),
        Kind::SmallInt | Kind::Int | Kind::BigInt => value.parse::<i64>().ok().map(Typed::Int),
        Kind::Decimal(_) => value
            .parse::<Decimal>()
            .ok()
            .or_else(|| Decimal::from_scientific(value).ok())
            .map(Typed::Decimal),
        Kind::Date => json::parse_date(value).map(Typed::Date),
        Kind::Instant => value
            .ends_with('Z')
            .then(|| json::parse_instant(value))
            .flatten()
            .map(Typed::Instant),
        _ => return Err(invalid(key)),
    };
    parsed.ok_or_else(|| bad_value(key, value))
}

fn bind(query: &mut QueryBuilder<Postgres>, value: Typed) {
    match value {
        Typed::Bool(v) => query.push_bind(v),
        Typed::Uuid(v) => query.push_bind(v),
        Typed::Int(v) => query.push_bind(v),
        Typed::Decimal(v) => query.push_bind(v),
        Typed::Date(v) => query.push_bind(v),
        Typed::Instant(v) => query.push_bind(v),
    };
}

// Booleans, UUIDs, numbers and dates: compared by value
fn value(
    query: &mut QueryBuilder<Postgres>,
    column: &Column,
    op: &str,
    values: &[&str],
    key: &str,
) -> Result<(), Problem> {
    let sql = &column.sql;
    let ordered = !matches!(column.kind, Kind::Bool | Kind::Uuid);
    match op {
        "null" => {
            query.push(if column.nullable {
                format!(" and {sql} is null")
            } else {
                " and false".to_string()
            });
            return Ok(());
        }
        "nnull" => {
            query.push(if column.nullable {
                format!(" and {sql} is not null")
            } else {
                " and true".to_string()
            });
            return Ok(());
        }
        "in" => {
            let parsed = values
                .iter()
                .map(|v| parse(column.kind, v, key))
                .collect::<Result<Vec<_>, _>>()?;
            query.push(format!(" and {sql} in ("));
            for (i, value) in parsed.into_iter().enumerate() {
                if i > 0 {
                    query.push(", ");
                }
                bind(query, value);
            }
            query.push(")");
            return Ok(());
        }
        "eq" | "ne" => {}
        "gt" | "gte" | "lt" | "lte" if ordered => {}
        _ => return Err(invalid(key)),
    }
    for text in values {
        let value = parse(column.kind, text, key)?;
        let operator = match op {
            "eq" => "=",
            "ne" => "<>",
            "gt" => ">",
            "gte" => ">=",
            "lt" => "<",
            _ => "<=",
        };
        if op == "ne" && column.nullable {
            query.push(format!(" and ({sql} is null or {sql} <> "));
            bind(query, value);
            query.push(")");
        } else {
            query.push(format!(" and {sql} {operator} "));
            bind(query, value);
        }
    }
    Ok(())
}

/// The order by of ?sort=name,-rgb (or repeated), then the id so pages never repeat a row
pub fn order_by(
    columns: &[Column],
    params: &[(String, String)],
    id: &str,
) -> Result<String, Problem> {
    let mut parts = vec![];
    for (_, param) in params.iter().filter(|(k, _)| k == "sort") {
        for part in param.split(',') {
            let name = part.trim();
            if name.is_empty() {
                continue;
            }
            let (name, descending) = match name.strip_prefix('-') {
                Some(rest) => (rest, true),
                None => (name, false),
            };
            let column = columns
                .iter()
                .find(|c| c.name == name && !c.kind.is_list())
                .ok_or_else(|| Problem::bad_request(format!("Ordenação inválida: '{param}'.")))?;
            parts.push(format!(
                "{}{}",
                column.sql,
                if descending { " desc" } else { "" }
            ));
        }
    }
    parts.push(id.to_string());
    Ok(format!(" order by {}", parts.join(", ")))
}
