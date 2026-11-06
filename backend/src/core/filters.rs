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
use sea_orm::sea_query::{BinOper, Condition, Expr, ExprTrait, Func, LikeExpr, Order};
use uuid::Uuid;

use super::db::{Conditions, col};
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
        col(&self.sql)
    }
}

// Not '\\': some databases read a backslash inside a string literal as an escape
pub fn escape_like(value: &str) -> String {
    value
        .replace('!', "!!")
        .replace('%', "!%")
        .replace('_', "!_")
}

/// The text without accents and in lower case, public.search_text (the migration
/// global/m20261106_000001_search): "João", "JOAO" and "joao" are the same
pub fn search_text(expr: impl Into<Expr>) -> Expr {
    Func::cust("public.search_text").arg(expr.into()).into()
}

/// The LIKE pattern of a text search (?q=): contains the text, its wildcards escaped with !
pub fn search_pattern(text: &str) -> String {
    format!("%{}%", escape_like(text.trim()))
}

/// search_text(expr) like search_text(pattern) escape '!': the search of the lists, without
/// case and accents, on the trigram indexes of search_text
pub fn search_expr(expr: impl Into<Expr>, pattern: &str) -> Expr {
    search_text(expr).binary(
        BinOper::Like,
        search_text(Expr::val(pattern)).binary(BinOper::Escape, Expr::val("!")),
    )
}

/// The search of the column (name or table.name)
pub fn search(column: &str, pattern: &str) -> Expr {
    search_expr(col(column), pattern)
}

/// lower(column) like the pattern, with ! as the escape (the filters of a field)
pub fn like(column: &str, pattern: String) -> Expr {
    lower(col(column)).like(LikeExpr::new(pattern).escape('!'))
}

fn lower(expr: Expr) -> Expr {
    Func::lower(expr).into()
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
        let pattern = search_pattern(q);
        let any = search.iter().fold(Condition::any(), |any, sql| {
            any.add(self::search(sql, &pattern))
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
    let c = || column.expr();
    match op {
        "null" => {
            query.and(Condition::any().add(c().is_null()).add(c().eq("")));
            return Ok(());
        }
        "nnull" => {
            query.and(Condition::all().add(c().is_not_null()).add(c().ne("")));
            return Ok(());
        }
        "in" => {
            let list: Vec<String> = values.iter().map(|v| v.to_lowercase()).collect();
            query.and(lower(c()).is_in(list));
            return Ok(());
        }
        "eq" | "ne" | "contains" | "ncontains" | "startswith" | "endswith" => {}
        _ => return Err(invalid(key)),
    }
    for value in values {
        let lower = value.to_lowercase();
        let escaped = escape_like(&lower);
        match op {
            "eq" => query.and(self::lower(c()).eq(lower)),
            "ne" => query.and(
                Condition::any()
                    .add(c().is_null())
                    .add(self::lower(c()).ne(lower)),
            ),
            "contains" => query.and(like(sql, format!("%{escaped}%"))),
            "ncontains" => {
                query.and(Condition::any().add(c().is_null()).add(
                    self::lower(c()).not_like(LikeExpr::new(format!("%{escaped}%")).escape('!')),
                ))
            }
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
                Expr::val(false)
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
    parts.push((col(id), Order::Asc));
    Ok(parts)
}
