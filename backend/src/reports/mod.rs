//! Reports (04 §12.2, 02 §17): the catalog of what the user may emit, and each report in
//! JSON, CSV or PDF from the same query. The queries are SQL on a read transaction of the
//! request, on the tables of the schema of the company.

mod catalog;
pub mod pdf;

use crate::core::db::{self, Conn, DbConn, Row as DbRow};
use crate::entities::global::{company, custom_user};
use sea_orm::EntityTrait;
use std::collections::HashMap;
use std::sync::OnceLock;
use std::time::{Duration, Instant};

use async_trait::async_trait;
use axum::Router;
use axum::extract::{Path, State};
use axum::http::header::{ACCEPT, CACHE_CONTROL, CONTENT_DISPOSITION, CONTENT_TYPE, RETRY_AFTER};
use axum::http::{HeaderMap, HeaderValue};
use axum::response::{IntoResponse, Response};
use axum::routing::get;
use chrono::{DateTime, Days, NaiveDate, Utc};
use rust_decimal::Decimal;
use rust_decimal::prelude::ToPrimitive;
use serde_json::{Map, Value, json};
use tokio::sync::Semaphore;
use uuid::Uuid;

pub use catalog::all;

use crate::core::access::Caller;
use crate::core::http::{self, Origin};
use crate::core::ids;
use crate::core::json::instant;
use crate::core::problem::{ApiError, ApiResult, Problem};
use crate::state::AppState;
use crate::stock::service::scale;
use crate::util::enums;

// The period of dateFrom and dateTo (04 §12.2)
pub const MAX_PERIOD_DAYS: i64 = 366;

/// How a column is formatted
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub enum Type {
    Text,
    Money,
    Quantity,
    Percent,
    Integer,
    Date,
    DateTime,
}

impl Type {
    fn name(self) -> &'static str {
        match self {
            Type::Text => "text",
            Type::Money => "money",
            Type::Quantity => "quantity",
            Type::Percent => "percent",
            Type::Integer => "integer",
            Type::Date => "date",
            Type::DateTime => "datetime",
        }
    }
}

/// A column of the rows: key of the row, label for the CSV and the screens, type for the
/// formatting, and whether it is summed (by group and in the total)
#[derive(Clone, Copy, Debug)]
pub struct Column {
    pub key: &'static str,
    pub label: &'static str,
    pub kind: Type,
    pub sum: bool,
}

pub const fn col(key: &'static str, label: &'static str) -> Column {
    typed(key, label, Type::Text)
}

pub const fn typed(key: &'static str, label: &'static str, kind: Type) -> Column {
    Column {
        key,
        label,
        kind,
        sum: false,
    }
}

pub const fn money(key: &'static str, label: &'static str) -> Column {
    summed(key, label, Type::Money)
}

pub const fn summed(key: &'static str, label: &'static str, kind: Type) -> Column {
    Column {
        key,
        label,
        kind,
        sum: true,
    }
}

/// The type of a parameter of the catalog
#[derive(Clone, Copy, PartialEq, Eq)]
pub enum Kind {
    Date,
    Month,
    Uuid,
    Enum,
    Boolean,
    Decimal,
}

impl Kind {
    fn name(self) -> &'static str {
        match self {
            Kind::Date => "date",
            Kind::Month => "month",
            Kind::Uuid => "uuid",
            Kind::Enum => "enum",
            Kind::Boolean => "boolean",
            Kind::Decimal => "decimal",
        }
    }
}

/// The allowed values of an enum parameter: listed, or those of an enum of /v1/enums
#[derive(Clone, Copy)]
pub enum Values {
    None,
    List(&'static [&'static str]),
    Enum(&'static str),
}

#[derive(Clone, Copy)]
pub struct Param {
    pub name: &'static str,
    pub label: &'static str,
    pub kind: Kind,
    pub required: bool,
    pub default: Option<&'static str>,
    pub values: Values,
}

impl Param {
    pub const fn of(name: &'static str, label: &'static str, kind: Kind) -> Param {
        Param {
            name,
            label,
            kind,
            required: false,
            default: None,
            values: Values::None,
        }
    }

    pub const fn need(name: &'static str, label: &'static str, kind: Kind) -> Param {
        Param {
            required: true,
            ..Param::of(name, label, kind)
        }
    }

    pub const fn choice(
        name: &'static str,
        label: &'static str,
        default: &'static str,
        values: &'static [&'static str],
    ) -> Param {
        Param {
            default: Some(default),
            values: Values::List(values),
            ..Param::of(name, label, Kind::Enum)
        }
    }

    pub const fn list(
        name: &'static str,
        label: &'static str,
        required: bool,
        values: &'static [&'static str],
    ) -> Param {
        Param {
            required,
            values: Values::List(values),
            ..Param::of(name, label, Kind::Enum)
        }
    }

    pub const fn flag(name: &'static str, label: &'static str, default: bool) -> Param {
        Param {
            default: Some(if default { "true" } else { "false" }),
            ..Param::of(name, label, Kind::Boolean)
        }
    }

    pub const fn number(name: &'static str, label: &'static str, default: &'static str) -> Param {
        Param {
            default: Some(default),
            ..Param::of(name, label, Kind::Decimal)
        }
    }

    pub const fn enumerated(
        name: &'static str,
        label: &'static str,
        required: bool,
        enum_name: &'static str,
    ) -> Param {
        Param {
            required,
            values: Values::Enum(enum_name),
            ..Param::of(name, label, Kind::Enum)
        }
    }

    fn values(&self) -> Option<Vec<&'static str>> {
        match self.values {
            Values::None => None,
            Values::List(list) => Some(list.to_vec()),
            Values::Enum(name) => Some(enums::values(name)),
        }
    }

    fn json(&self) -> Value {
        json!({
            "name": self.name,
            "label": self.label,
            "type": self.kind.name(),
            "required": self.required,
            "defaultValue": self.default,
            "values": self.values(),
        })
    }
}

/// A value of a row or of a query
#[derive(Clone, Debug, PartialEq)]
pub enum Cell {
    Null,
    Text(String),
    Int(i64),
    Decimal(Decimal),
    Date(NaiveDate),
    Instant(DateTime<Utc>),
    Uuid(Uuid),
    Bool(bool),
}

impl Cell {
    pub fn text(&self) -> Option<&str> {
        match self {
            Cell::Text(text) => Some(text),
            _ => None,
        }
    }

    pub fn string(&self) -> Option<String> {
        self.text().map(str::to_string)
    }

    pub fn decimal(&self) -> Decimal {
        self.number().unwrap_or_default()
    }

    /// A number (decimal or integer), for the sums
    pub fn number(&self) -> Option<Decimal> {
        match self {
            Cell::Decimal(value) => Some(*value),
            Cell::Int(value) => Some(Decimal::from(*value)),
            _ => None,
        }
    }

    pub fn int(&self) -> i64 {
        match self {
            Cell::Int(value) => *value,
            _ => 0,
        }
    }

    pub fn uuid(&self) -> Option<Uuid> {
        match self {
            Cell::Uuid(value) => Some(*value),
            _ => None,
        }
    }

    pub fn date(&self) -> Option<NaiveDate> {
        match self {
            Cell::Date(value) => Some(*value),
            _ => None,
        }
    }

    pub fn instant(&self) -> Option<DateTime<Utc>> {
        match self {
            Cell::Instant(value) => Some(*value),
            _ => None,
        }
    }

    pub fn is_null(&self) -> bool {
        *self == Cell::Null
    }

    fn json(&self) -> Value {
        match self {
            Cell::Null => Value::Null,
            Cell::Text(text) => json!(text),
            Cell::Int(value) => json!(value),
            Cell::Decimal(value) => json!(value.to_string()),
            Cell::Date(value) => json!(value.to_string()),
            Cell::Instant(value) => json!(instant(value)),
            Cell::Uuid(value) => json!(value),
            Cell::Bool(value) => json!(value),
        }
    }
}

macro_rules! cell_from {
    ($($t:ty => $v:ident),*) => {
        $(impl From<$t> for Cell {
            fn from(value: $t) -> Cell {
                Cell::$v(value.into())
            }
        }
        impl From<Option<$t>> for Cell {
            fn from(value: Option<$t>) -> Cell {
                value.map_or(Cell::Null, |v| Cell::$v(v.into()))
            }
        })*
    };
}

cell_from!(String => Text, &str => Text, i64 => Int, Decimal => Decimal, NaiveDate => Date,
    DateTime<Utc> => Instant, Uuid => Uuid, bool => Bool);

/// A row of a report: the values by key, in their order (with "group" when grouped)
#[derive(Clone, Debug, Default)]
pub struct Row(pub Vec<(&'static str, Cell)>);

static NULL: Cell = Cell::Null;

impl Row {
    pub fn get(&self, key: &str) -> &Cell {
        self.0
            .iter()
            .find(|(k, _)| *k == key)
            .map_or(&NULL, |(_, v)| v)
    }

    pub fn set(&mut self, key: &'static str, value: impl Into<Cell>) {
        let value = value.into();
        match self.0.iter_mut().find(|(k, _)| *k == key) {
            Some(slot) => slot.1 = value,
            None => self.0.push((key, value)),
        }
    }

    fn json(&self) -> Value {
        Value::Object(
            self.0
                .iter()
                .map(|(k, v)| (k.to_string(), v.json()))
                .collect(),
        )
    }
}

/// row!["sku" => sku, "name" => name]
#[macro_export]
macro_rules! row {
    ($($key:literal => $value:expr),* $(,)?) => {
        $crate::reports::Row(vec![$(($key, $crate::reports::Cell::from($value))),*])
    };
}

/// The result: the visible columns (without the cost columns when the user cannot see
/// them), the rows, and the lines after the totals
pub struct Data {
    pub columns: Vec<Column>,
    pub rows: Vec<Row>,
    pub notes: Vec<String>,
}

impl Data {
    pub fn new(columns: Vec<Column>, rows: Vec<Row>) -> Data {
        Data {
            columns,
            rows,
            notes: vec![],
        }
    }
}

/// The columns less the keys
pub fn without(columns: &[Column], keys: &[&str]) -> Vec<Column> {
    columns
        .iter()
        .filter(|c| !keys.contains(&c.key))
        .copied()
        .collect()
}

/// Who may emit a report
pub enum Access {
    Permission(&'static str),
    // The permission and products.view_cost (all cost)
    WithCost(&'static str),
    // The operators of a cash session, or cash_sessions.read_all
    CashSession,
}

#[async_trait]
pub trait Query: Sync {
    async fn run(&self, context: &mut Context<'_>) -> ApiResult<Data>;
}

/// A report of 04 §12.2: its catalog entry (parameters, columns, orientation of the PDF)
/// and the query that the three formats share (02 §17.1)
pub struct Report {
    pub id: &'static str,
    pub title: &'static str,
    pub description: &'static str,
    pub file_name: &'static str,
    pub access: Access,
    pub landscape: bool,
    pub columns: &'static [Column],
    pub params: &'static [Param],
    // The label of the groups, when the rows carry "group" (a header and subtotals in the PDF)
    pub group: Option<&'static str>,
    pub query: &'static dyn Query,
}

impl Report {
    fn permission(&self) -> Option<&'static str> {
        match self.access {
            Access::Permission(p) | Access::WithCost(p) => Some(p),
            Access::CashSession => None,
        }
    }

    async fn allowed(&self, state: &AppState, caller: &Caller) -> ApiResult<bool> {
        Ok(match self.access {
            Access::Permission(p) => caller.can(state, p).await?,
            Access::WithCost(p) => {
                caller.can(state, p).await? && caller.can(state, "products.view_cost").await?
            }
            Access::CashSession => {
                caller.can(state, catalog::CASH_READ_ALL).await?
                    || caller.can(state, "cash_sessions.open").await?
            }
        })
    }
}

/// An argument of a query
pub enum Arg {
    Uuid(Uuid),
    Uuids(Vec<Uuid>),
    Text(String),
    Date(NaiveDate),
    Instant(DateTime<Utc>),
    Decimal(Decimal),
}

macro_rules! arg_from {
    ($($t:ty => $v:ident),*) => {
        $(impl From<$t> for Arg {
            fn from(value: $t) -> Arg {
                Arg::$v(value.into())
            }
        })*
    };
}

arg_from!(Uuid => Uuid, Vec<Uuid> => Uuids, String => Text, &str => Text, NaiveDate => Date,
    DateTime<Utc> => Instant, Decimal => Decimal);

/// The SQL of a report: $1 is the company, and the conditions are added only when their
/// value is given (with "?" for it)
pub struct Sql {
    text: String,
    args: Vec<Arg>,
}

impl Sql {
    pub fn new(text: impl Into<String>) -> Sql {
        Sql {
            text: text.into(),
            args: vec![],
        }
    }

    pub fn push(&mut self, text: &str) -> &mut Sql {
        self.text.push_str(text);
        self
    }

    /// The placeholder of an argument, pushed with it
    pub fn value(&mut self, arg: impl Into<Arg>) -> &mut Sql {
        self.args.push(arg.into());
        let placeholder = format!("${}", self.args.len());
        self.text.push_str(&placeholder);
        self
    }

    pub fn and<T: Into<Arg>>(&mut self, condition: &str, value: Option<T>) -> &mut Sql {
        if let Some(value) = value {
            self.args.push(value.into());
            let placeholder = format!("${}", self.args.len());
            self.text.push_str(" and ");
            self.text.push_str(&condition.replace('?', &placeholder));
        }
        self
    }

    pub fn when(&mut self, on: bool, condition: &str) -> &mut Sql {
        if on {
            self.text.push_str(" and ");
            self.text.push_str(condition);
        }
        self
    }
}

/// The value of a parameter, by its type
#[derive(Clone)]
enum Given {
    Date(NaiveDate),
    Uuid(Uuid),
    Text(String),
    Bool(bool),
    Decimal(Decimal),
}

/// The validated parameters, the user, the connection and the filters as text (02 §17.2)
pub struct Context<'a> {
    pub state: &'a AppState,
    pub caller: &'a Caller,
    pub tenant: String,
    conn: Conn,
    values: HashMap<&'static str, Given>,
    pub filters: Vec<String>,
    names: HashMap<Uuid, String>,
}

impl Context<'_> {
    pub fn date(&self, name: &str) -> Option<NaiveDate> {
        match self.values.get(name) {
            Some(Given::Date(date)) => Some(*date),
            _ => None,
        }
    }

    // The first day of the month
    pub fn month(&self, name: &str) -> Option<NaiveDate> {
        self.date(name)
    }

    pub fn uuid(&self, name: &str) -> Option<Uuid> {
        match self.values.get(name) {
            Some(Given::Uuid(id)) => Some(*id),
            _ => None,
        }
    }

    pub fn string(&self, name: &str) -> Option<&str> {
        match self.values.get(name) {
            Some(Given::Text(text)) => Some(text),
            _ => None,
        }
    }

    pub fn flag(&self, name: &str) -> bool {
        matches!(self.values.get(name), Some(Given::Bool(true)))
    }

    pub fn decimal(&self, name: &str) -> Decimal {
        match self.values.get(name) {
            Some(Given::Decimal(value)) => *value,
            _ => Decimal::ZERO,
        }
    }

    /// dateFrom as an instant of the company: the start of the day
    pub fn start(&self) -> DateTime<Utc> {
        ids::start_of_day(self.date("dateFrom").unwrap_or_else(ids::today))
    }

    /// The start of the day after dateTo
    pub fn end(&self) -> DateTime<Utc> {
        ids::start_of_day(self.date("dateTo").unwrap_or_else(ids::today) + Days::new(1))
    }

    pub fn user_id(&self) -> Uuid {
        self.caller.user_id
    }

    pub async fn can(&self, permission: &str) -> ApiResult<bool> {
        self.caller.can(self.state, permission).await
    }

    /// A filter shown in the PDF header, when it has a value
    pub fn filter(&mut self, label: &str, value: Option<impl AsRef<str>>) {
        if let Some(value) = value
            && !value.as_ref().trim().is_empty()
        {
            self.filters.push(format!("{label}: {}", value.as_ref()));
        }
    }

    /// The name of the row of the parameter, for the filters; 422 when it does not exist
    pub async fn name_of(&mut self, table: &str, param: &str) -> ApiResult<Option<String>> {
        self.field_of(table, param, "name").await
    }

    pub async fn field_of(
        &mut self,
        table: &str,
        param: &str,
        field: &str,
    ) -> ApiResult<Option<String>> {
        let Some(id) = self.uuid(param) else {
            return Ok(None);
        };
        let mut sql = Sql::new(format!("select {field} from {table} where id = "));
        sql.value(id);
        let rows = self.rows(&sql).await?;
        match rows.first() {
            Some(row) => Ok(row[0].string()),
            None => Err(Problem::field(param, "Registro não encontrado.").into()),
        }
    }

    /// The rows of a query; dates, instants, numbers (integers or decimals), texts, uuids
    /// and booleans by the types of the columns
    pub async fn rows(&mut self, sql: &Sql) -> ApiResult<Vec<Vec<Cell>>> {
        let mut query = db::query(sql.text.clone());
        for arg in &sql.args {
            query = match arg {
                Arg::Uuid(v) => query.bind(*v),
                Arg::Uuids(v) => query.bind(v.clone()),
                Arg::Text(v) => query.bind(v.clone()),
                Arg::Date(v) => query.bind(*v),
                Arg::Instant(v) => query.bind(*v),
                Arg::Decimal(v) => query.bind(*v),
            };
        }
        let rows = query.fetch_all(&self.conn).await?;
        rows.iter().map(|r| cells(r)).collect()
    }

    pub async fn scalar(&mut self, sql: &Sql) -> ApiResult<Cell> {
        let rows = self.rows(sql).await?;
        Ok(rows
            .into_iter()
            .next()
            .and_then(|r| r.into_iter().next())
            .unwrap_or(Cell::Null))
    }

    /// The category and its subcategories
    pub async fn with_subcategories(&mut self, id: Uuid) -> ApiResult<Vec<Uuid>> {
        let mut sql =
            Sql::new("with recursive tree (id) as (select id from product_category where id = ");
        sql.value(id).push(
            " union select c.id from product_category c join tree t on c.parent_id = t.id) select id from tree",
        );
        Ok(self
            .rows(&sql)
            .await?
            .iter()
            .filter_map(|r| r[0].uuid())
            .collect())
    }

    /// The names of the users by id, looked up once each
    pub async fn user_name(&mut self, id: Option<Uuid>) -> ApiResult<Option<String>> {
        let Some(id) = id else { return Ok(None) };
        if let Some(name) = self.names.get(&id) {
            return Ok(Some(name.clone()));
        }
        let name = custom_user::Entity::find_by_id(id)
            .one(&*self.conn)
            .await?
            .map(|u| u.name);
        let name = name.unwrap_or_else(|| id.to_string());
        self.names.insert(id, name.clone());
        Ok(Some(name))
    }

    pub fn conn(&self) -> &DbConn {
        &self.conn
    }
}

// A row as cells, each by the type of its column: a type is tried while the column is not of
// it (the check runs before the decode), so null and the right type are taken at once
fn cells(row: &DbRow) -> ApiResult<Vec<Cell>> {
    let mut cells = Vec::with_capacity(row.len());
    for i in 0..row.len() {
        cells.push(cell(row, i)?);
    }
    Ok(cells)
}

fn cell(row: &DbRow, i: usize) -> ApiResult<Cell> {
    fn of<T: sea_orm::TryGetable>(row: &DbRow, i: usize, to: fn(T) -> Cell) -> Option<Cell> {
        row.try_get::<Option<T>, usize>(i)
            .ok()
            .map(|v| v.map_or(Cell::Null, to))
    }
    of::<String>(row, i, Cell::Text)
        .or_else(|| of::<Decimal>(row, i, Cell::Decimal))
        .or_else(|| of::<i64>(row, i, Cell::Int))
        .or_else(|| of::<i32>(row, i, |v| Cell::Int(i64::from(v))))
        .or_else(|| of::<i16>(row, i, |v| Cell::Int(i64::from(v))))
        .or_else(|| of::<NaiveDate>(row, i, Cell::Date))
        .or_else(|| of::<DateTime<Utc>>(row, i, Cell::Instant))
        .or_else(|| of::<Uuid>(row, i, Cell::Uuid))
        .or_else(|| of::<bool>(row, i, Cell::Bool))
        .ok_or_else(|| ApiError::Internal(format!("The column {i} of a report has no known type")))
}

static PT_BR_GROUP: char = '.';

// 1234567.891 -> "1.234.567,891" with the places given (rounded half away from zero)
fn grouped(value: Decimal, places: u32, trim: bool) -> String {
    let rounded = scale(value, places);
    let text = rounded.abs().to_string();
    let (int, frac) = text.split_once('.').unwrap_or((&text, ""));
    let mut out = String::new();
    for (i, c) in int.chars().enumerate() {
        if i > 0 && (int.len() - i).is_multiple_of(3) {
            out.push(PT_BR_GROUP);
        }
        out.push(c);
    }
    let frac = if trim {
        frac.trim_end_matches('0')
    } else {
        frac
    };
    if !frac.is_empty() {
        out.push(',');
        out.push_str(frac);
    }
    if rounded.is_sign_negative() && !rounded.is_zero() {
        out.insert(0, '-');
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
    format!(
        "{}.{}.{}/{}-{}",
        &value[..2],
        &value[2..5],
        &value[5..8],
        &value[8..12],
        &value[12..]
    )
}

pub fn day(date: NaiveDate) -> String {
    date.format("%d/%m/%Y").to_string()
}

/// The text of a value in the CSV: a decimal comma, dates as dd/MM/yyyy, as a spreadsheet in
/// pt-BR opens them
pub fn text(value: &Cell) -> String {
    match value {
        Cell::Null => String::new(),
        Cell::Text(text) => text.clone(),
        Cell::Int(v) => v.to_string(),
        Cell::Decimal(v) => v.to_string().replace('.', ","),
        Cell::Date(date) => day(*date),
        Cell::Instant(at) => ids::local(*at).format("%d/%m/%Y %H:%M").to_string(),
        Cell::Uuid(id) => id.to_string(),
        Cell::Bool(flag) => if *flag { "Sim" } else { "Não" }.to_string(),
    }
}

/// The value in a PDF cell: R$ #,##0.00, #,##0.00%, #,##0 and #,##0.###
pub fn format(value: &Cell, kind: Type) -> String {
    match value {
        Cell::Decimal(number) => match kind {
            Type::Money => brl(*number),
            Type::Percent => format!("{}%", grouped(*number, 2, false)),
            Type::Integer => grouped(*number, 0, false),
            _ => grouped(*number, 3, true),
        },
        Cell::Int(number) => grouped(Decimal::from(*number), 0, false),
        _ => text(value),
    }
}

/// The CSV of a report (04 §12.2): ";" separated, UTF-8 with BOM, CRLF
fn csv(report: &Report, data: &Data) -> String {
    let mut out = String::from("\u{FEFF}");
    let mut line = |values: Vec<String>| {
        let quoted: Vec<String> = values
            .into_iter()
            .map(|v| {
                if v.contains(';') || v.contains('"') || v.contains('\n') {
                    format!("\"{}\"", v.replace('"', "\"\""))
                } else {
                    v
                }
            })
            .collect();
        out.push_str(&quoted.join(";"));
        out.push_str("\r\n");
    };
    let mut header = vec![];
    if let Some(group) = report.group {
        header.push(group.to_string());
    }
    header.extend(data.columns.iter().map(|c| c.label.to_string()));
    line(header);
    for row in &data.rows {
        let mut values = vec![];
        if report.group.is_some() {
            values.push(text(row.get("group")));
        }
        values.extend(data.columns.iter().map(|c| text(row.get(c.key))));
        line(values);
    }
    out
}

/// count and the sums of the summed columns
pub fn totals_of(data: &Data) -> Vec<(String, Cell)> {
    let mut totals = vec![("count".to_string(), Cell::Int(data.rows.len() as i64))];
    for column in data.columns.iter().filter(|c| c.sum) {
        let sum: Decimal = data
            .rows
            .iter()
            .filter_map(|row| row.get(column.key).number())
            .sum();
        let value = if column.kind == Type::Integer {
            Cell::Int(sum.trunc().to_i64().unwrap_or_default())
        } else {
            Cell::Decimal(sum)
        };
        totals.push((column.key.to_string(), value));
    }
    totals
}

fn column_json(column: &Column) -> Value {
    json!({"key": column.key, "label": column.label, "type": column.kind.name(), "sum": column.sum})
}

async fn list(State(state): State<AppState>, caller: Caller) -> ApiResult<Response> {
    let mut entries = vec![];
    for report in all() {
        if report.allowed(&state, &caller).await? {
            entries.push(json!({
                "id": report.id,
                "title": report.title,
                "description": report.description,
                "permission": report.permission(),
                "orientation": if report.landscape { "landscape" } else { "portrait" },
                "params": report.params.iter().map(Param::json).collect::<Vec<_>>(),
                "columns": report.columns.iter().map(column_json).collect::<Vec<_>>(),
                "formats": ["json", "csv", "pdf"],
            }));
        }
    }
    Ok(http::ok(Value::Array(entries)))
}

fn format_of(format: Option<&str>, accept: Option<&str>) -> ApiResult<&'static str> {
    match format.map(str::trim).filter(|f| !f.is_empty()) {
        None => Ok(match accept {
            Some(a) if a.contains("application/pdf") => "pdf",
            Some(a) if a.contains("text/csv") => "csv",
            _ => "json",
        }),
        Some("json") => Ok("json"),
        Some("csv") => Ok("csv"),
        Some("pdf") => Ok("pdf"),
        Some(_) => Err(Problem::field("format", "Use json, csv ou pdf.").into()),
    }
}

/// The parameters by the catalog: defaults, types, allowed values; a period of dateFrom
/// and dateTo of at most 366 days (04 §12.2)
fn values(report: &Report, origin: &Origin) -> ApiResult<HashMap<&'static str, Given>> {
    let mut values = HashMap::new();
    for param in report.params {
        let raw = origin
            .param(param.name)
            .map(str::trim)
            .filter(|v| !v.is_empty())
            .or(param.default);
        let Some(raw) = raw else {
            if param.required {
                return Err(Problem::field(param.name, "Obrigatório.").into());
            }
            continue;
        };
        let invalid = || ApiError::from(Problem::field(param.name, "Valor inválido."));
        let value = match param.kind {
            Kind::Date => {
                Given::Date(NaiveDate::parse_from_str(raw, "%Y-%m-%d").map_err(|_| invalid())?)
            }
            Kind::Month => Given::Date(
                NaiveDate::parse_from_str(&format!("{raw}-01"), "%Y-%m-%d")
                    .map_err(|_| invalid())?,
            ),
            Kind::Uuid => Given::Uuid(Uuid::parse_str(raw).map_err(|_| invalid())?),
            Kind::Boolean => match raw {
                "true" => Given::Bool(true),
                "false" => Given::Bool(false),
                _ => return Err(invalid()),
            },
            Kind::Decimal => Given::Decimal(raw.parse().map_err(|_| invalid())?),
            Kind::Enum => {
                let allowed = param.values().unwrap_or_default();
                if !allowed.contains(&raw) {
                    let message = format!("Use {}.", allowed.join(", "));
                    return Err(Problem::field(param.name, message).into());
                }
                Given::Text(raw.to_string())
            }
        };
        values.insert(param.name, value);
    }
    if let (Some(Given::Date(from)), Some(Given::Date(to))) =
        (values.get("dateFrom"), values.get("dateTo"))
    {
        if to < from {
            return Err(
                Problem::field("dateTo", "A data final deve ser depois da inicial.").into(),
            );
        }
        if (*to - *from).num_days() >= MAX_PERIOD_DAYS {
            let message = format!("O período é de no máximo {MAX_PERIOD_DAYS} dias.");
            return Err(Problem::field("dateTo", message).into());
        }
    }
    Ok(values)
}

// The period first, then what the report added
fn filters(context: &Context) -> Vec<String> {
    let mut filters = vec![];
    let (from, to) = (context.date("dateFrom"), context.date("dateTo"));
    if from.is_some() || to.is_some() {
        let show = |d: Option<NaiveDate>| d.map_or("…".to_string(), day);
        filters.push(format!("Período: {} a {}", show(from), show(to)));
    }
    filters.extend(context.filters.iter().cloned());
    filters
}

async fn pdf_header(
    state: &AppState,
    caller: &Caller,
    report: &Report,
    filters: &[String],
) -> ApiResult<pdf::Header> {
    let company = caller.company()?;
    let global = state.db.global().await?;
    let found = company::Entity::find_by_id(company)
        .one(&*global)
        .await?
        .ok_or_else(|| ApiError::Internal(format!("The company {company} is gone")))?;
    let (cnpj_of, legal, trade, logo_path) = (
        found.id,
        found.legal_name,
        found.trade_name,
        found.logo_path,
    );
    let user = custom_user::Entity::find_by_id(caller.user_id)
        .one(&*global)
        .await?
        .map(|u| u.name);
    drop(global);
    let logo = match logo_path {
        Some(path) => state.images.storage.read(&path).await.unwrap_or_else(|e| {
            tracing::warn!("Could not read the logo {path}: {e}");
            None
        }),
        None => None,
    };
    Ok(pdf::Header {
        company_name: if trade.trim().is_empty() {
            legal
        } else {
            trade
        },
        company_cnpj: cnpj(&cnpj_of),
        logo,
        title: report.title.to_string(),
        filters: filters.join(" · "),
        generated_at: ids::now(),
        generated_by: user,
    })
}

fn permits(state: &AppState) -> &'static Semaphore {
    static PERMITS: OnceLock<Semaphore> = OnceLock::new();
    PERMITS.get_or_init(|| Semaphore::new(state.settings.report_max_concurrent))
}

/// At most REPORT_MAX_CONCURRENT at once; the others wait up to REPORT_TIMEOUT_SECONDS
async fn render(
    state: &AppState,
    report: &'static Report,
    data: Data,
    totals: Vec<(String, Cell)>,
    header: pdf::Header,
) -> ApiResult<Vec<u8>> {
    let wait = Duration::from_secs(state.settings.report_timeout_seconds);
    let Ok(Ok(_permit)) = tokio::time::timeout(wait, permits(state).acquire()).await else {
        return Err(Problem::new(
            503,
            "service_unavailable",
            "Serviço indisponível",
            "Muitos relatórios sendo gerados; tente de novo em instantes.",
        )
        .into());
    };
    tokio::task::spawn_blocking(move || pdf::render(report, &data, &totals, &header))
        .await
        .map_err(|e| ApiError::Internal(e.to_string()))
}

// curva-abc-2026-07-01-a-2026-09-30.pdf: the period, the month or the day of emission (02 §17.3)
fn download(
    body: Vec<u8>,
    content_type: &str,
    report: &Report,
    context: &Context,
    extension: &str,
) -> Response {
    let suffix = match (
        context.date("dateFrom"),
        context.date("dateTo"),
        context.month("month"),
    ) {
        (Some(from), Some(to), _) => format!("{from}-a-{to}"),
        (_, _, Some(month)) => month.format("%Y-%m").to_string(),
        _ => ids::today().to_string(),
    };
    let disposition = format!(
        "attachment; filename=\"{}-{suffix}.{extension}\"",
        report.file_name
    );
    let mut response = body.into_response();
    let headers = response.headers_mut();
    headers.insert(
        CONTENT_TYPE,
        HeaderValue::from_str(content_type).expect("a type"),
    );
    if let Ok(value) = HeaderValue::from_str(&disposition) {
        headers.insert(CONTENT_DISPOSITION, value);
    }
    headers.insert(CACHE_CONTROL, HeaderValue::from_static("no-store"));
    response
}

async fn emit(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
    origin: Origin,
    headers: HeaderMap,
) -> ApiResult<Response> {
    let tenant = caller.company()?.to_string();
    let report = all()
        .iter()
        .find(|r| r.id == id)
        .ok_or_else(Problem::not_found)?;
    if !report.allowed(&state, &caller).await? {
        let message = format!(
            "Permissão necessária: {}",
            report.permission().unwrap_or("cash_sessions.open")
        );
        return Err(Problem::forbidden("forbidden", message).into());
    }
    let accept = headers.get(ACCEPT).and_then(|v| v.to_str().ok());
    let format = format_of(origin.param("format"), accept)?;
    let values = values(report, &origin)?;
    let mut context = Context {
        state: &state,
        caller: &caller,
        conn: state.db.read(&tenant).await?,
        tenant,
        values,
        filters: vec![],
        names: HashMap::new(),
    };
    let clock = Instant::now();
    let data = report.query.run(&mut context).await?;
    if data.rows.len() > state.settings.report_max_rows {
        let message = format!(
            "O relatório passa de {} linhas; restrinja os filtros.",
            state.settings.report_max_rows
        );
        return Err(
            Problem::new(422, "report_too_large", "Relatório muito grande", message).into(),
        );
    }
    let filters = filters(&context);
    let totals = totals_of(&data);
    let rows = data.rows.len();
    let response = match format {
        "csv" => download(
            csv(report, &data).into_bytes(),
            "text/csv; charset=UTF-8",
            report,
            &context,
            "csv",
        ),
        "pdf" => {
            let header = pdf_header(&state, &caller, report, &filters).await?;
            let body = render(&state, report, data, totals, header).await;
            match body {
                Ok(body) => download(body, "application/pdf", report, &context, "pdf"),
                Err(e) => {
                    let mut response = e.into_response();
                    if response.status() == 503 {
                        response
                            .headers_mut()
                            .insert(RETRY_AFTER, HeaderValue::from_static("1"));
                    }
                    return Ok(response);
                }
            }
        }
        _ => {
            let mut totals_json = Map::new();
            for (key, value) in &totals {
                totals_json.insert(key.clone(), value.json());
            }
            http::ok(json!({
                "report": report.id,
                "title": report.title,
                "filters": filters,
                "columns": data.columns.iter().map(column_json).collect::<Vec<_>>(),
                "rows": data.rows.iter().map(Row::json).collect::<Vec<_>>(),
                "totals": totals_json,
                "notes": data.notes,
                "generatedAt": instant(&ids::now()),
            }))
        }
    };
    tracing::info!(
        "Report {} ({format}): {rows} rows in {} ms, tenant {}, user {}",
        report.id,
        clock.elapsed().as_millis(),
        context.tenant,
        caller.user_id
    );
    Ok(response)
}

pub fn routes() -> Router<AppState> {
    Router::new()
        .route("/v1/reports", get(list))
        .route("/v1/reports/{id}", get(emit))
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
        assert_eq!(format(&Cell::Decimal(d("12.5000")), Type::Quantity), "12,5");
        assert_eq!(format(&Cell::Decimal(d("33.333")), Type::Percent), "33,33%");
        assert_eq!(format(&Cell::Int(12345), Type::Integer), "12.345");
        assert_eq!(text(&Cell::Decimal(d("1234.50"))), "1234,50");
        assert_eq!(cnpj("12345678000195"), "12.345.678/0001-95");
    }

    #[test]
    fn conditions_are_added_only_with_a_value() {
        let mut sql = Sql::new("select 1 from t where true");
        sql.and("a = ?", Some(Uuid::nil()))
            .and::<Uuid>("b = ?", None)
            .when(true, "c")
            .and("d >= ?", Some("x"));
        assert_eq!(
            sql.text,
            "select 1 from t where true and a = $1 and c and d >= $2"
        );
        assert_eq!(sql.args.len(), 2);
    }
}
