//! The generic filters of the lists (CustomBaseResource):
//! - ?name=RED (equals) or ?name:op=value, op one of eq, ne, contains, ncontains,
//!   startswith, endswith, in (repeat the parameter per value), null and nnull (both ignore
//!   the value and treat "" as null). Text comparisons ignore case.
//! - Boolean, UUID, number and date fields take eq, ne, in, null and nnull, and numbers
//!   and dates also gt, gte, lt and lte (?salePrice:gte=10).
//! - ?q=text searches the given fields, ignoring case; ?sort=name,-rgb orders, then by id.
//!
//! The filters are sea-query conditions; the columns are the names the code gives (never
//! the request), and every value of the request is bound.

use rust_decimal::Decimal;
use sea_orm::Value;
use sea_orm::sea_query::{Condition, Expr, ExprTrait, Order};
use uuid::Uuid;

use super::db::Conditions;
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

    fn expr(&self) -> Expr {
        Expr::cust(self.sql.clone())
    }
}

// Not '\\': some databases read a backslash inside a string literal as an escape
pub fn escape_like(value: &str) -> String {
    value
        .replace('!', "!!")
        .replace('%', "!%")
        .replace('_', "!_")
}

/// lower(sql) like the pattern, with ! as the escape
pub fn like(sql: &str, pattern: String) -> Expr {
    Expr::cust_with_values(format!("lower({sql}) like $1 escape '!'"), [pattern])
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

/// Adds the conditions of the filters of params
pub fn apply(
    query: &mut Conditions,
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
        let any = search.iter().fold(Condition::any(), |any, sql| {
            any.add(like(sql, pattern.clone()))
        });
        query.and(any);
    }
    Ok(())
}

fn text(
    query: &mut Conditions,
    column: &Column,
    op: &str,
    values: &[&str],
    key: &str,
) -> Result<(), Problem> {
    let sql = &column.sql;
    match op {
        "null" => {
            query.sql(format!("({sql} is null or {sql} = '')"), []);
            return Ok(());
        }
        "nnull" => {
            query.sql(format!("({sql} is not null and {sql} <> '')"), []);
            return Ok(());
        }
        "in" => {
            let list: Vec<String> = values.iter().map(|v| v.to_lowercase()).collect();
            query.sql(format!("lower({sql}) = any($1)"), [list.into()]);
            return Ok(());
        }
        "eq" | "ne" | "contains" | "ncontains" | "startswith" | "endswith" => {}
        _ => return Err(invalid(key)),
    }
    for value in values {
        let lower = value.to_lowercase();
        let escaped = escape_like(&lower);
        match op {
            "eq" => query.sql(format!("lower({sql}) = $1"), [lower.into()]),
            "ne" => query.sql(
                format!("({sql} is null or lower({sql}) <> $1)"),
                [lower.into()],
            ),
            "contains" => query.and(like(sql, format!("%{escaped}%"))),
            "ncontains" => query.sql(
                format!("({sql} is null or lower({sql}) not like $1 escape '!')"),
                [format!("%{escaped}%").into()],
            ),
            "startswith" => query.and(like(sql, format!("{escaped}%"))),
            _ => query.and(like(sql, format!("%{escaped}"))),
        };
    }
    Ok(())
}

fn parse(kind: Kind, value: &str, key: &str) -> Result<Value, Problem> {
    let parsed: Option<Value> = match kind {
        Kind::Bool => match value.to_ascii_lowercase().as_str() {
            "true" => Some(true.into()),
            "false" => Some(false.into()),
            _ => None,
        },
        Kind::Uuid => parse_uuid(value)
            .or_else(|| Uuid::parse_str(value).ok())
            .map(Into::into),
        Kind::SmallInt | Kind::Int | Kind::BigInt => value.parse::<i64>().ok().map(Into::into),
        Kind::Decimal(_) => value
            .parse::<Decimal>()
            .ok()
            .or_else(|| Decimal::from_scientific(value).ok())
            .map(Into::into),
        Kind::Date => json::parse_date(value).map(Into::<Value>::into),
        Kind::Instant => value
            .ends_with('Z')
            .then(|| json::parse_instant(value))
            .flatten()
            .map(Into::<Value>::into),
        _ => return Err(invalid(key)),
    };
    parsed.ok_or_else(|| bad_value(key, value))
}

// Booleans, UUIDs, numbers and dates: compared by value
fn value(
    query: &mut Conditions,
    column: &Column,
    op: &str,
    values: &[&str],
    key: &str,
) -> Result<(), Problem> {
    let ordered = !matches!(column.kind, Kind::Bool | Kind::Uuid);
    match op {
        "null" => {
            query.and(if column.nullable {
                column.expr().is_null()
            } else {
                Expr::cust("false")
            });
            return Ok(());
        }
        "nnull" => {
            if column.nullable {
                query.and(column.expr().is_not_null());
            }
            return Ok(());
        }
        "in" => {
            let parsed = values
                .iter()
                .map(|v| parse(column.kind, v, key))
                .collect::<Result<Vec<_>, _>>()?;
            query.and(column.expr().is_in(parsed));
            return Ok(());
        }
        "eq" | "ne" => {}
        "gt" | "gte" | "lt" | "lte" if ordered => {}
        _ => return Err(invalid(key)),
    }
    for text in values {
        let value = parse(column.kind, text, key)?;
        let expr = column.expr();
        match op {
            "eq" => query.and(expr.eq(value)),
            "ne" if column.nullable => query.and(
                Condition::any()
                    .add(column.expr().is_null())
                    .add(expr.ne(value)),
            ),
            "ne" => query.and(expr.ne(value)),
            "gt" => query.and(expr.gt(value)),
            "gte" => query.and(expr.gte(value)),
            "lt" => query.and(expr.lt(value)),
            _ => query.and(expr.lte(value)),
        };
    }
    Ok(())
}

/// The order of ?sort=name,-rgb (or repeated), then the id so pages never repeat a row
pub fn order_by(
    columns: &[Column],
    params: &[(String, String)],
    id: &str,
) -> Result<Vec<(Expr, Order)>, Problem> {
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
            parts.push((
                column.expr(),
                if descending { Order::Desc } else { Order::Asc },
            ));
        }
    }
    parts.push((Expr::cust(id.to_string()), Order::Asc));
    Ok(parts)
}
