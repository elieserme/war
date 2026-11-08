//! The generic filters of the lists (docs/02-api.md §8.1):
//!   - `?name=RED` (equals) or `?name:op=value`, `op` one of eq, ne, contains, ncontains,
//!     startswith, endswith, in (the parameter repeated per value), null and nnull (both ignore
//!     the value and take "" as null). Text comparisons ignore case.
//!   - Boolean, UUID, number and date fields take eq, ne, in, null and nnull; numbers and dates
//!     also gt, gte, lt and lte (`?salePrice:gte=10`).
//!   - `?q=text` searches the fields of the resource ignoring case and accents
//!     (`public.search_text`, on the trigram indexes); `?sort=name,-rgb` orders, then by id.

use sea_orm::sea_query::{Alias, Expr, SimpleExpr};
use sea_orm::{Condition, Order, Value};

use crate::error::{Error, Result};

const RESERVED: [&str; 4] = ["page", "size", "sort", "q"];

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Kind {
    Text,
    Bool,
    Uuid,
    Int,
    Decimal,
    Date,
    Instant,
    /// A list (an array column): neither filtered nor sorted
    List,
}

/// What a filter or a sort may name, by its JSON name
#[derive(Debug, Clone, Copy)]
pub struct Column {
    pub name: &'static str,
    pub sql: &'static str,
    pub kind: Kind,
    pub nullable: bool,
}

pub const fn col(name: &'static str, sql: &'static str, kind: Kind, nullable: bool) -> Column {
    Column { name, sql, kind, nullable }
}

/// The id and the stamps every resource has
pub const STANDARD: [Column; 5] = [
    col("id", "id", Kind::Uuid, false),
    col("createdAt", "created_at", Kind::Instant, true),
    col("createdBy", "created_by", Kind::Uuid, true),
    col("updatedAt", "updated_at", Kind::Instant, true),
    col("updatedBy", "updated_by", Kind::Uuid, true),
];

/// `!` escapes the wildcards (a backslash in a literal reads differently in some databases)
pub fn escape_like(v: &str) -> String {
    v.replace('!', "!!").replace('%', "!%").replace('_', "!_")
}

/// The condition of `?q=`: one of the columns contains the text, without case and accents
pub fn search(text: &str, columns: &[&str]) -> Condition {
    let pattern = format!("%{}%", escape_like(text.trim()));
    columns.iter().fold(Condition::any(), |any, c| {
        any.add(Expr::cust_with_values(format!("public.search_text(\"{c}\") like public.search_text($1) escape '!'"), [pattern.clone()]))
    })
}

fn find<'a>(columns: &'a [Column], name: &str) -> Option<&'a Column> {
    columns.iter().find(|c| c.name == name && c.kind != Kind::List)
}

fn invalid(key: &str) -> Error {
    Error::BadRequest(format!("Filtro inválido: '{key}'."))
}

fn bad_value(key: &str, value: &str) -> Error {
    Error::BadRequest(format!("Valor inválido no filtro '{key}': '{value}'."))
}

fn custom(sql: String, values: Vec<Value>) -> SimpleExpr {
    Expr::cust_with_values(sql, values)
}

/// The condition of the filters of the parameters (in their order); `extra` names are the
/// resource's own
pub fn conditions(columns: &[Column], params: &[(String, String)], extra: &[&str], search_columns: &[&str]) -> Result<Condition> {
    let mut all = Condition::all();
    let mut groups: Vec<(&str, Vec<&str>)> = Vec::new();
    for (k, v) in params {
        match groups.iter_mut().find(|(g, _)| *g == k) {
            Some((_, values)) => values.push(v),
            None => groups.push((k, vec![v])),
        }
    }
    for (key, values) in groups {
        if RESERVED.contains(&key) || extra.contains(&key) {
            continue;
        }
        let (name, op) = key.split_once(':').unwrap_or((key, "eq"));
        let column = find(columns, name).ok_or_else(|| invalid(key))?;
        all = if column.kind == Kind::Text {
            text_filter(all, column, op, &values, key)?
        } else {
            value_filter(all, column, op, &values, key)?
        };
    }
    if let Some((_, text)) = params.iter().find(|(k, _)| k == "q")
        && !text.trim().is_empty() && !search_columns.is_empty() {
            all = all.add(search(text, search_columns));
        }
    Ok(all)
}

fn text_filter(mut all: Condition, c: &Column, op: &str, values: &[&str], key: &str) -> Result<Condition> {
    let sql = format!("\"{}\"", c.sql);
    match op {
        "null" => return Ok(all.add(Expr::cust(format!("({sql} is null or {sql} = '')")))),
        "nnull" => return Ok(all.add(Expr::cust(format!("({sql} is not null and {sql} <> '')")))),
        "in" => {
            let list: Vec<String> = values.iter().map(|v| v.to_lowercase()).collect();
            return Ok(all.add(custom(format!("lower({sql}) = any($1)"), vec![list.into()])));
        }
        "eq" | "ne" | "contains" | "ncontains" | "startswith" | "endswith" => {}
        _ => return Err(invalid(key)),
    }
    for value in values {
        let lower = value.to_lowercase();
        let escaped = escape_like(&lower);
        all = all.add(match op {
            "eq" => custom(format!("lower({sql}) = $1"), vec![lower.into()]),
            "ne" => custom(format!("({sql} is null or lower({sql}) <> $1)"), vec![lower.into()]),
            "contains" => custom(format!("lower({sql}) like $1 escape '!'"), vec![format!("%{escaped}%").into()]),
            "ncontains" => custom(format!("({sql} is null or lower({sql}) not like $1 escape '!')"), vec![format!("%{escaped}%").into()]),
            "startswith" => custom(format!("lower({sql}) like $1 escape '!'"), vec![format!("{escaped}%").into()]),
            _ => custom(format!("lower({sql}) like $1 escape '!'"), vec![format!("%{escaped}").into()]),
        });
    }
    Ok(all)
}

fn parse(kind: Kind, value: &str, key: &str) -> Result<Value> {
    let parsed: Option<Value> = match kind {
        Kind::Bool => match value.to_lowercase().as_str() {
            "true" => Some(true.into()),
            "false" => Some(false.into()),
            _ => None,
        },
        Kind::Uuid => uuid::Uuid::parse_str(value).ok().map(Into::into),
        Kind::Int => value.parse::<i64>().ok().map(Into::into),
        Kind::Decimal => value.parse::<rust_decimal::Decimal>().ok().map(Into::into),
        Kind::Date => chrono::NaiveDate::parse_from_str(value, "%Y-%m-%d").ok().map(Into::into),
        Kind::Instant => value
            .ends_with('Z')
            .then(|| chrono::DateTime::parse_from_rfc3339(value).ok())
            .flatten()
            .map(Into::into),
        Kind::Text | Kind::List => return Err(invalid(key)),
    };
    parsed.ok_or_else(|| bad_value(key, value))
}

fn value_filter(mut all: Condition, c: &Column, op: &str, values: &[&str], key: &str) -> Result<Condition> {
    let sql = format!("\"{}\"", c.sql);
    let ordered = c.kind != Kind::Bool && c.kind != Kind::Uuid;
    let operator = match op {
        "null" => return Ok(all.add(Expr::cust(if c.nullable { format!("{sql} is null") } else { "false".into() }))),
        "nnull" => return Ok(all.add(Expr::cust(if c.nullable { format!("{sql} is not null") } else { "true".into() }))),
        "in" => {
            let parsed = values.iter().map(|v| parse(c.kind, v, key)).collect::<Result<Vec<_>>>()?;
            let marks = (1..=parsed.len()).map(|i| format!("${i}")).collect::<Vec<_>>().join(", ");
            return Ok(all.add(custom(format!("{sql} in ({marks})"), parsed)));
        }
        "eq" => "=",
        "ne" => "<>",
        "gt" | "gte" | "lt" | "lte" if ordered => match op {
            "gt" => ">",
            "gte" => ">=",
            "lt" => "<",
            _ => "<=",
        },
        _ => return Err(invalid(key)),
    };
    for text in values {
        let value = parse(c.kind, text, key)?;
        all = all.add(if op == "ne" && c.nullable {
            custom(format!("({sql} is null or {sql} <> $1)"), vec![value])
        } else {
            custom(format!("{sql} {operator} $1"), vec![value])
        });
    }
    Ok(all)
}

/// The order of `?sort=name,-rgb` (or repeated), then the id, so pages never repeat a row
pub fn order(columns: &[Column], params: &[(String, String)]) -> Result<Vec<(SimpleExpr, Order)>> {
    let mut parts = Vec::new();
    for (k, v) in params.iter().filter(|(k, _)| k == "sort") {
        let _ = k;
        for part in v.split(',') {
            let name = part.trim();
            if name.is_empty() {
                continue;
            }
            let (name, order) = match name.strip_prefix('-') {
                Some(n) => (n, Order::Desc),
                None => (name, Order::Asc),
            };
            let column = find(columns, name).ok_or_else(|| Error::BadRequest(format!("Ordenação inválida: '{v}'.")))?;
            parts.push((Expr::col(Alias::new(column.sql)), order));
        }
    }
    parts.push((Expr::col(Alias::new("id")), Order::Asc));
    Ok(parts)
}

/// `?page=0&size=20`: the page from 0, any size from 1
pub fn paging(params: &[(String, String)]) -> Result<(u64, u64)> {
    let read = |name: &str, fallback: i64| -> Result<i64> {
        match params.iter().find(|(k, _)| k == name).map(|(_, v)| v.as_str()) {
            None | Some("") => Ok(fallback),
            Some(text) => text.parse::<i32>().map(i64::from).map_err(|_| Error::BadRequest("page ou size inválido.".into())),
        }
    };
    let (page, size) = (read("page", 0)?, read("size", 20)?);
    if page < 0 || size < 1 {
        return Err(Error::BadRequest("page ou size inválido.".into()));
    }
    Ok((page as u64, size as u64))
}

fn filled<'a>(params: &'a [(String, String)], name: &str) -> Option<&'a str> {
    params.iter().find(|(k, v)| k == name && !v.trim().is_empty()).map(|(_, v)| v.as_str())
}

/// A UUID parameter; 400 when it is not one
pub fn uuid_param(params: &[(String, String)], name: &str) -> Result<Option<uuid::Uuid>> {
    filled(params, name)
        .map(|v| uuid::Uuid::parse_str(v.trim()).map_err(|_| Error::BadRequest(format!("Valor inválido no filtro '{name}'."))))
        .transpose()
}

/// A yyyy-MM-dd parameter; 400 when it is not one
pub fn date_param(params: &[(String, String)], name: &str) -> Result<Option<chrono::NaiveDate>> {
    filled(params, name)
        .map(|v| chrono::NaiveDate::parse_from_str(v, "%Y-%m-%d").map_err(|_| Error::BadRequest(format!("Valor inválido no filtro '{name}'."))))
        .transpose()
}

/// A text parameter, none when blank
pub fn text_param(params: &[(String, String)], name: &str) -> Option<String> {
    filled(params, name).map(str::to_string)
}

/// A parameter true in any case
pub fn flag(params: &[(String, String)], name: &str) -> bool {
    params.iter().any(|(k, v)| k == name && v.eq_ignore_ascii_case("true"))
}

#[cfg(test)]
mod tests {
    use super::*;

    const COLUMNS: [Column; 2] = [col("name", "name", Kind::Text, false), col("isSystem", "is_system", Kind::Bool, false)];

    fn p(list: &[(&str, &str)]) -> Vec<(String, String)> {
        list.iter().map(|(k, v)| (k.to_string(), v.to_string())).collect()
    }

    #[test]
    fn refuses_what_it_does_not_know() {
        assert!(conditions(&COLUMNS, &p(&[("nope", "x")]), &[], &[]).is_err());
        assert!(conditions(&COLUMNS, &p(&[("isSystem:gt", "true")]), &[], &[]).is_err());
        assert!(conditions(&COLUMNS, &p(&[("isSystem", "maybe")]), &[], &[]).is_err());
        assert!(conditions(&COLUMNS, &p(&[("name:contains", "a"), ("isSystem", "true"), ("page", "1")]), &[], &[]).is_ok());
        assert!(order(&COLUMNS, &p(&[("sort", "-name,nope")])).is_err());
        assert_eq!(order(&COLUMNS, &p(&[("sort", "-name")])).unwrap().len(), 2);
        assert_eq!(paging(&p(&[("size", "5")])).unwrap(), (0, 5));
        assert!(paging(&p(&[("size", "0")])).is_err());
        assert_eq!(escape_like("10%_!"), "10!%!_!!");
    }
}
