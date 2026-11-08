//! The reports (04 §12.2, 02 §17): the catalog of what the user may emit, and each report in
//! JSON, CSV or PDF from the same query. The queries filter `tenant_id = $1` (the company of
//! the caller), on top of the row level security.

mod catalog;
pub mod format;
mod pdf;

use std::collections::HashMap;
use std::sync::Arc;
use std::time::Duration;

use chrono::NaiveDate;
use rust_decimal::Decimal;
use sea_orm::{ConnectionTrait, DatabaseConnection, DatabaseTransaction, QueryResult, Statement, TryGetable, Value};
use serde_json::{Value as Json, json};
use tokio::sync::Semaphore;
use uuid::Uuid;

use crate::clock::{self, Instant};
use crate::crud::Actor;
use crate::enums;
use crate::error::{Error, Result};
use crate::tenant;
pub use catalog::REPORTS;
use format::{cell_text, day};

/// The period of dateFrom and dateTo (04 §12.2)
pub const MAX_PERIOD_DAYS: i64 = 366;
const VIEW_COST: &str = "products.view_cost";
const CASH_READ_ALL: &str = "cash_sessions.read_all";

/// How a column is formatted
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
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

/// A column of the rows: the key of the row, the label of the CSV and the screens, the type
/// of the formatting, and whether it is summed (by group and in the total)
#[derive(Debug, Clone, Copy)]
pub struct Column {
    pub key: &'static str,
    pub label: &'static str,
    pub kind: Type,
    pub sum: bool,
}

impl Column {
    fn json(&self) -> Json {
        json!({ "key": self.key, "label": self.label, "type": self.kind.name(), "sum": self.sum })
    }
}

/// The type of a parameter of the catalog
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum Kind {
    Date,
    Month,
    Uuid,
    Enum,
    Boolean,
    Decimal,
}

#[derive(Debug, Clone, Copy)]
pub struct Param {
    pub name: &'static str,
    pub label: &'static str,
    pub kind: Kind,
    pub required: bool,
    pub default: Option<&'static str>,
    /// The allowed values of an enum: listed, or those of an enum of /v1/enums
    pub list: &'static [&'static str],
    pub enumeration: Option<&'static str>,
}

impl Param {
    fn values(&self) -> Option<Vec<&'static str>> {
        match self.enumeration {
            Some(name) => Some(enums::values(name)),
            None if self.kind == Kind::Enum => Some(self.list.to_vec()),
            None => None,
        }
    }

    fn json(&self) -> Json {
        let kind = match self.kind {
            Kind::Date => "date",
            Kind::Month => "month",
            Kind::Uuid => "uuid",
            Kind::Enum => "enum",
            Kind::Boolean => "boolean",
            Kind::Decimal => "decimal",
        };
        json!({ "name": self.name, "label": self.label, "type": kind, "required": self.required, "defaultValue": self.default,
            "values": self.values() })
    }
}

/// A value of a row
#[derive(Debug, Clone, PartialEq)]
pub enum Cell {
    Null,
    Text(String),
    Int(i64),
    Dec(Decimal),
    Date(NaiveDate),
    Instant(Instant),
    Uuid(Uuid),
    Bool(bool),
}

impl Cell {
    /// A number (decimal or integer), for the sums
    pub fn number(&self) -> Option<Decimal> {
        match self {
            Cell::Dec(d) => Some(*d),
            Cell::Int(n) => Some(Decimal::from(*n)),
            _ => None,
        }
    }

    fn json(&self) -> Json {
        match self {
            Cell::Null => Json::Null,
            Cell::Text(s) => json!(s),
            Cell::Int(n) => json!(n),
            Cell::Dec(d) => json!(d.to_string()),
            Cell::Date(d) => json!(d.format("%Y-%m-%d").to_string()),
            Cell::Instant(i) => json!(crate::json::instant::text(i)),
            Cell::Uuid(u) => json!(u),
            Cell::Bool(b) => json!(b),
        }
    }
}

macro_rules! cells {
    ($($t:ty => $v:ident),*) => {$(
        impl From<$t> for Cell {
            fn from(v: $t) -> Cell { Cell::$v(v.into()) }
        }
        impl From<Option<$t>> for Cell {
            fn from(v: Option<$t>) -> Cell { v.map_or(Cell::Null, |v| Cell::$v(v.into())) }
        }
    )*};
}
cells!(String => Text, &str => Text, i64 => Int, Decimal => Dec, NaiveDate => Date, Instant => Instant, Uuid => Uuid, bool => Bool);

/// A row of a report: the values by key, in their order (with "group" when grouped)
#[derive(Debug, Clone, Default)]
pub struct Row {
    cells: Vec<(&'static str, Cell)>,
}

static NULL: Cell = Cell::Null;

impl Row {
    pub fn new() -> Row {
        Row::default()
    }

    pub fn with(mut self, key: &'static str, value: impl Into<Cell>) -> Row {
        self.set(key, value);
        self
    }

    pub fn set(&mut self, key: &'static str, value: impl Into<Cell>) {
        let value = value.into();
        match self.cells.iter_mut().find(|(k, _)| *k == key) {
            Some(cell) => cell.1 = value,
            None => self.cells.push((key, value)),
        }
    }

    pub fn get(&self, key: &str) -> &Cell {
        self.cells.iter().find(|(k, _)| *k == key).map_or(&NULL, |(_, v)| v)
    }

    fn json(&self) -> Json {
        Json::Object(self.cells.iter().map(|(k, v)| (k.to_string(), v.json())).collect())
    }
}

/// The result: the visible columns (without the cost columns when the user cannot see
/// them), the rows, and the lines after the totals
#[derive(Debug, Clone, Default)]
pub struct Data {
    pub columns: Vec<Column>,
    pub rows: Vec<Row>,
    pub notes: Vec<String>,
}

impl Data {
    fn new(columns: Vec<Column>, rows: Vec<Row>) -> Data {
        Data { columns, rows, notes: Vec::new() }
    }
}

/// The columns less the keys
fn without(columns: &[Column], keys: &[&str]) -> Vec<Column> {
    columns.iter().filter(|c| !keys.contains(&c.key)).copied().collect()
}

/// Who may emit a report: the permission, the permission and products.view_cost (all cost),
/// or the operators of a cash session (or cash_sessions.read_all)
#[derive(Debug, Clone, Copy)]
pub enum Access {
    Permission(&'static str),
    WithCost(&'static str),
    CashSession,
}

/// A report of 04 §12.2: its catalog entry (parameters, columns, orientation of the PDF);
/// the query that the three formats share (02 §17.1) is `catalog::run`
#[derive(Debug)]
pub struct Report {
    pub id: &'static str,
    pub title: &'static str,
    pub description: &'static str,
    pub file_name: &'static str,
    pub access: Access,
    pub landscape: bool,
    pub columns: &'static [Column],
    pub params: &'static [Param],
    /// The label of the groups, when the rows carry "group" (a header and subtotals in the PDF)
    pub group: Option<&'static str>,
}

impl Report {
    fn permission(&self) -> Option<&'static str> {
        match self.access {
            Access::Permission(p) | Access::WithCost(p) => Some(p),
            Access::CashSession => None,
        }
    }

    fn allowed(&self, actor: &Actor) -> bool {
        let can = |p| actor.access.can(p);
        match self.access {
            Access::CashSession => can(CASH_READ_ALL) || can("cash_sessions.open"),
            Access::WithCost(p) => can(p) && can(VIEW_COST),
            Access::Permission(p) => can(p),
        }
    }
}

/// The SQL of a report: `$1` is the company; the conditions are added only when their value
/// is given (with "?" for it)
pub struct Sql {
    text: String,
    args: Vec<Value>,
}

impl Sql {
    fn new(tenant: &str, text: &str) -> Sql {
        Sql { text: text.to_string(), args: vec![tenant.into()] }
    }

    fn push(&mut self, text: &str) -> &mut Sql {
        self.text.push_str(text);
        self
    }

    /// The placeholder of an argument, pushed with it
    fn value(&mut self, arg: impl Into<Value>) -> &mut Sql {
        self.args.push(arg.into());
        self.text.push_str(&format!("${}", self.args.len()));
        self
    }

    fn and<V: Into<Value>>(&mut self, condition: &str, value: Option<V>) -> &mut Sql {
        if let Some(v) = value {
            self.args.push(v.into());
            self.text.push_str(" and ");
            self.text.push_str(&condition.replace('?', &format!("${}", self.args.len())));
        }
        self
    }

    fn when(&mut self, on: bool, condition: &str) -> &mut Sql {
        if on {
            self.text.push_str(" and ");
            self.text.push_str(condition);
        }
        self
    }

    /// `(…)` of the ids, for an `in`; `(null)` matches none
    fn list(&mut self, ids: &[Uuid]) -> &mut Sql {
        if ids.is_empty() {
            return self.push("(null)");
        }
        self.text.push('(');
        for (i, id) in ids.iter().enumerate() {
            if i > 0 {
                self.text.push_str(", ");
            }
            self.value(*id);
        }
        self.push(")")
    }

    /// `and column in (…)` when the ids are given
    fn and_in(&mut self, column: &str, ids: Option<&[Uuid]>) -> &mut Sql {
        if let Some(ids) = ids {
            self.push(&format!(" and {column} in "));
            self.list(ids);
        }
        self
    }

    fn statement(&self) -> Statement {
        Statement::from_sql_and_values(sea_orm::DbBackend::Postgres, &self.text, self.args.clone())
    }
}

/// The columns of a row of a query
trait Get {
    fn at<T: TryGetable>(&self, i: usize) -> Result<T>;
}

impl Get for QueryResult {
    fn at<T: TryGetable>(&self, i: usize) -> Result<T> {
        Ok(self.try_get_by_index(i)?)
    }
}

/// A parameter as given
#[derive(Debug, Clone)]
enum Given {
    Date(NaiveDate),
    Uuid(Uuid),
    Text(String),
    Bool(bool),
    Dec(Decimal),
}

/// The validated parameters, the user, the transaction and the filters as text (02 §17.2)
pub struct Context<'a> {
    txn: &'a DatabaseTransaction,
    actor: &'a Actor,
    values: HashMap<&'static str, Given>,
    filters: Vec<String>,
    names: HashMap<Uuid, String>,
}

impl Context<'_> {
    fn tenant(&self) -> &str {
        &self.actor.tenant
    }

    fn sql(&self, text: &str) -> Sql {
        Sql::new(self.tenant(), text)
    }

    fn date(&self, name: &str) -> Option<NaiveDate> {
        match self.values.get(name) {
            Some(Given::Date(d)) => Some(*d),
            _ => None,
        }
    }

    fn uuid(&self, name: &str) -> Option<Uuid> {
        match self.values.get(name) {
            Some(Given::Uuid(id)) => Some(*id),
            _ => None,
        }
    }

    fn string(&self, name: &str) -> Option<String> {
        match self.values.get(name) {
            Some(Given::Text(s)) => Some(s.clone()),
            _ => None,
        }
    }

    fn string_or(&self, name: &str, fallback: &str) -> String {
        self.string(name).unwrap_or_else(|| fallback.to_string())
    }

    fn flag(&self, name: &str) -> bool {
        matches!(self.values.get(name), Some(Given::Bool(true)))
    }

    fn decimal(&self, name: &str) -> Decimal {
        match self.values.get(name) {
            Some(Given::Dec(d)) => *d,
            _ => Decimal::ZERO,
        }
    }

    fn can(&self, permission: &str) -> bool {
        self.actor.access.can(permission)
    }

    fn user(&self) -> Uuid {
        self.actor.user
    }

    /// dateFrom as an instant of the company: the start of the day
    fn start(&self) -> Instant {
        clock::start_of_day(self.date("dateFrom").unwrap_or_else(clock::today))
    }

    /// The start of the day after dateTo
    fn end(&self) -> Instant {
        clock::start_of_day(self.date("dateTo").unwrap_or_else(clock::today) + chrono::Duration::days(1))
    }

    /// A filter shown in the PDF header, when it has a value
    fn filter(&mut self, label: &str, value: Option<impl AsRef<str>>) {
        if let Some(v) = value.filter(|v| !v.as_ref().trim().is_empty()) {
            self.filters.push(format!("{label}: {}", v.as_ref()));
        }
    }

    /// The name of the row of the parameter, for the filters; 422 when it does not exist
    async fn name_of(&self, table: &str, param: &str) -> Result<Option<String>> {
        let Some(id) = self.uuid(param) else { return Ok(None) };
        let mut sql = self.sql(&format!("select name from {table} where tenant_id = $1 and id = "));
        sql.value(id);
        match self.rows(&sql).await?.first() {
            None => Err(Error::invalid(param, "Registro não encontrado.")),
            Some(r) => r.at(0),
        }
    }

    async fn rows(&self, sql: &Sql) -> Result<Vec<QueryResult>> {
        Ok(self.txn.query_all_raw(sql.statement()).await?)
    }

    /// The category of categoryId and its subcategories
    async fn categories(&self) -> Result<Option<Vec<Uuid>>> {
        let Some(id) = self.uuid("categoryId") else { return Ok(None) };
        let mut sql = self.sql("with recursive tree (id) as (select id from product_category where tenant_id = $1 and id = ");
        sql.value(id).push(" union select c.id from product_category c join tree t on c.parent_id = t.id where c.tenant_id = $1) select id from tree");
        Ok(Some(self.rows(&sql).await?.iter().map(|r| r.at(0)).collect::<Result<_>>()?))
    }

    /// The name of a user, looked up once each
    async fn user_name(&mut self, id: Option<Uuid>) -> Result<Option<String>> {
        let Some(id) = id else { return Ok(None) };
        if let Some(name) = self.names.get(&id) {
            return Ok(Some(name.clone()));
        }
        let row = self.txn.query_one_raw(Statement::from_sql_and_values(sea_orm::DbBackend::Postgres,
            "select name from custom_user where id = $1", [id.into()])).await?;
        let name = match row {
            Some(r) => r.at(0)?,
            None => id.to_string(),
        };
        self.names.insert(id, name.clone());
        Ok(Some(name))
    }
}

/// The sums of the report: the count and the sums of the summed columns
fn totals_of(data: &Data) -> Vec<(&'static str, Cell)> {
    let mut totals = vec![("count", Cell::Int(data.rows.len() as i64))];
    for column in data.columns.iter().filter(|c| c.sum) {
        let sum: Decimal = data.rows.iter().filter_map(|r| r.get(column.key).number()).sum();
        totals.push((column.key, if column.kind == Type::Integer { Cell::Int(sum.trunc().try_into().unwrap_or_default()) } else { Cell::Dec(sum) }));
    }
    totals
}

/// The CSV of a report (04 §12.2): ";" separated, UTF-8 with BOM, CRLF
fn csv(report: &Report, data: &Data) -> String {
    let mut out = String::from('\u{FEFF}');
    let mut line = |values: Vec<String>| {
        let quoted: Vec<String> = values.into_iter().map(|v| {
            if v.contains([';', '"', '\n']) { format!("\"{}\"", v.replace('"', "\"\"")) } else { v }
        }).collect();
        out.push_str(&quoted.join(";"));
        out.push_str("\r\n");
    };
    let mut header: Vec<String> = report.group.map(str::to_string).into_iter().collect();
    header.extend(data.columns.iter().map(|c| c.label.to_string()));
    line(header);
    for row in &data.rows {
        let mut values: Vec<String> = report.group.map(|_| cell_text(row.get("group"))).into_iter().collect();
        values.extend(data.columns.iter().map(|c| cell_text(row.get(c.key))));
        line(values);
    }
    out
}

/// What a report emits
pub enum Emitted {
    Json(Json),
    File { body: Vec<u8>, content_type: &'static str, file_name: String },
}

/// The limits of the emission: REPORT_MAX_ROWS, and at most REPORT_MAX_CONCURRENT PDFs at
/// once, the others waiting up to REPORT_TIMEOUT_SECONDS
#[derive(Clone)]
pub struct Reports {
    permits: Arc<Semaphore>,
    max_rows: usize,
    timeout: Duration,
}

impl Reports {
    pub fn new(max_rows: usize, max_concurrent: usize, timeout: Duration) -> Reports {
        Reports { permits: Arc::new(Semaphore::new(max_concurrent.max(1))), max_rows: max_rows.max(1), timeout }
    }
}

fn find(id: &str) -> Option<&'static Report> {
    REPORTS.iter().find(|r| r.id == id)
}

/// The catalog of what the caller may emit
pub fn list(actor: &Actor) -> Vec<Json> {
    REPORTS.iter().filter(|r| r.allowed(actor)).map(|r| json!({
        "id": r.id, "title": r.title, "description": r.description, "permission": r.permission(),
        "orientation": if r.landscape { "landscape" } else { "portrait" },
        "params": r.params.iter().map(Param::json).collect::<Vec<_>>(),
        "columns": r.columns.iter().map(Column::json).collect::<Vec<_>>(),
        "formats": ["json", "csv", "pdf"],
    })).collect()
}

/// The format asked (?format=, else the Accept header)
fn format_of(given: Option<&str>, accept: &str) -> Result<&'static str> {
    match given.map(str::trim).filter(|f| !f.is_empty()) {
        None if accept.contains("application/pdf") => Ok("pdf"),
        None if accept.contains("text/csv") => Ok("csv"),
        None => Ok("json"),
        Some("json") => Ok("json"),
        Some("csv") => Ok("csv"),
        Some("pdf") => Ok("pdf"),
        Some(_) => Err(Error::invalid("format", "Use json, csv ou pdf.")),
    }
}

fn param<'a>(params: &'a [(String, String)], name: &str) -> Option<&'a str> {
    params.iter().find(|(k, _)| k == name).map(|(_, v)| v.as_str())
}

/// The parameters by the catalog: defaults, types, allowed values; a period of dateFrom and
/// dateTo of at most 366 days (04 §12.2)
fn values(report: &Report, params: &[(String, String)]) -> Result<HashMap<&'static str, Given>> {
    let mut values = HashMap::new();
    for p in report.params {
        let mut raw = param(params, p.name).unwrap_or("").trim().to_string();
        if raw.is_empty() && let Some(d) = p.default {
            raw = d.to_string();
        }
        if raw.is_empty() {
            if p.required {
                return Err(Error::invalid(p.name, "Obrigatório."));
            }
            continue;
        }
        let invalid = || Error::invalid(p.name, "Valor inválido.");
        let value = match p.kind {
            Kind::Date | Kind::Month => {
                let text = if p.kind == Kind::Month { format!("{raw}-01") } else { raw.clone() };
                Given::Date(NaiveDate::parse_from_str(&text, "%Y-%m-%d").map_err(|_| invalid())?)
            }
            Kind::Uuid if raw.len() == 36 => Given::Uuid(Uuid::parse_str(&raw).map_err(|_| invalid())?),
            Kind::Uuid => return Err(invalid()),
            Kind::Boolean => match raw.as_str() {
                "true" => Given::Bool(true),
                "false" => Given::Bool(false),
                _ => return Err(invalid()),
            },
            Kind::Decimal => Given::Dec(raw.parse().map_err(|_| invalid())?),
            Kind::Enum => {
                let allowed = p.values().unwrap_or_default();
                if !allowed.contains(&raw.as_str()) {
                    return Err(Error::invalid(p.name, format!("Use {}.", allowed.join(", "))));
                }
                Given::Text(raw)
            }
        };
        values.insert(p.name, value);
    }
    if let (Some(Given::Date(from)), Some(Given::Date(to))) = (values.get("dateFrom"), values.get("dateTo")) {
        if to < from {
            return Err(Error::invalid("dateTo", "A data final deve ser depois da inicial."));
        }
        if (*to - *from).num_days() >= MAX_PERIOD_DAYS {
            return Err(Error::invalid("dateTo", format!("O período é de no máximo {MAX_PERIOD_DAYS} dias.")));
        }
    }
    Ok(values)
}

/// The period first, then what the report added
fn filters_of(c: &Context) -> Vec<String> {
    let mut filters = Vec::new();
    let (from, to) = (c.date("dateFrom"), c.date("dateTo"));
    if from.is_some() || to.is_some() {
        let show = |d: Option<NaiveDate>| d.map_or_else(|| "…".to_string(), day);
        filters.push(format!("Período: {} a {}", show(from), show(to)));
    }
    filters.extend(c.filters.iter().cloned());
    filters
}

/// curva-abc-2026-07-01-a-2026-09-30.pdf: the period, the month or the day of emission
/// (02 §17.3)
fn file_name(report: &Report, c: &Context, extension: &str) -> String {
    let suffix = match (c.date("dateFrom"), c.date("dateTo"), c.date("month")) {
        (Some(from), Some(to), _) => format!("{}-a-{}", from.format("%Y-%m-%d"), to.format("%Y-%m-%d")),
        (_, _, Some(month)) => month.format("%Y-%m").to_string(),
        _ => clock::today().format("%Y-%m-%d").to_string(),
    };
    format!("{}-{suffix}.{extension}", report.file_name)
}

/// The header of the PDF: the company, its logo and who emits it
async fn header(db: &impl ConnectionTrait, actor: &Actor, report: &Report, filters: &[String]) -> Result<pdf::Header> {
    let company = db.query_one_raw(Statement::from_sql_and_values(sea_orm::DbBackend::Postgres,
        "select id, legal_name, trade_name, logo_path from company where id = $1", [actor.tenant.clone().into()])).await?
        .ok_or(Error::NotFound)?;
    let (id, legal, trade, logo_path): (String, String, String, Option<String>) = (company.at(0)?, company.at(1)?, company.at(2)?, company.at(3)?);
    let user = db.query_one_raw(Statement::from_sql_and_values(sea_orm::DbBackend::Postgres,
        "select name from custom_user where id = $1", [actor.user.into()])).await?.map(|r| r.at::<String>(0)).transpose()?;
    let logo = match logo_path {
        Some(path) => match actor.images.read(&path).await {
            Ok(data) => data,
            Err(e) => {
                tracing::warn!(path, error = %e, "Could not read the logo");
                None
            }
        },
        None => None,
    };
    Ok(pdf::Header {
        company_name: if trade.trim().is_empty() { legal } else { trade }, company_cnpj: format::cnpj(&id), logo,
        title: report.title.to_string(), filters: filters.join(" · "), generated_at: clock::now(), generated_by: user,
    })
}

/// A report in the format asked (?format= or Accept): 404 for an unknown one, 403 without
/// its permission, 422 for a parameter or a result too large
pub async fn emit(db: &DatabaseConnection, actor: &Actor, reports: &Reports, id: &str, params: &[(String, String)], accept: &str)
    -> Result<Emitted> {
    let report = find(id).ok_or(Error::NotFound)?;
    if !report.allowed(actor) {
        let permission = report.permission().unwrap_or("cash_sessions.open");
        return Err(Error::Forbidden("forbidden", format!("Permissão necessária: {permission}")));
    }
    let format = format_of(param(params, "format"), accept)?;
    let values = values(report, params)?;
    let clock = std::time::Instant::now();
    let txn = tenant::begin(db, &actor.tenant).await?;
    let mut context = Context { txn: &txn, actor, values, filters: Vec::new(), names: HashMap::new() };
    let data = catalog::run(report, &mut context).await?;
    if data.rows.len() > reports.max_rows {
        return Err(Error::Status(422, "report_too_large", "Relatório muito grande",
            format!("O relatório passa de {} linhas; restrinja os filtros.", reports.max_rows)));
    }
    let filters = filters_of(&context);
    let totals = totals_of(&data);
    let emitted = match format {
        "csv" => Emitted::File { body: csv(report, &data).into_bytes(), content_type: "text/csv; charset=UTF-8",
            file_name: file_name(report, &context, "csv") },
        "pdf" => {
            let header = header(&txn, actor, report, &filters).await?;
            let file_name = file_name(report, &context, "pdf");
            let _permit = tokio::time::timeout(reports.timeout, reports.permits.clone().acquire_owned()).await
                .map_err(|_| Error::Status(503, "service_unavailable", "Serviço indisponível",
                    "Muitos relatórios sendo gerados; tente de novo em instantes.".into()))?
                .expect("semaphore");
            let rows = data.rows.len();
            let body = tokio::task::spawn_blocking(move || pdf::render(report, &data, &totals, &header)).await
                .map_err(|e| Error::Internal(e.to_string()))?;
            tracing::info!("Report {} (pdf): {rows} rows in {} ms, tenant {}, user {}", report.id, clock.elapsed().as_millis(), actor.tenant, actor.user);
            txn.commit().await?;
            return Ok(Emitted::File { body, content_type: "application/pdf", file_name });
        }
        _ => Emitted::Json(json!({
            "report": report.id, "title": report.title, "filters": filters,
            "columns": data.columns.iter().map(Column::json).collect::<Vec<_>>(),
            "rows": data.rows.iter().map(Row::json).collect::<Vec<_>>(),
            "totals": Json::Object(totals.iter().map(|(k, v)| (k.to_string(), v.json())).collect()),
            "notes": data.notes, "generatedAt": crate::json::instant::text(&clock::now()),
        })),
    };
    tracing::info!("Report {} ({format}): {} rows in {} ms, tenant {}, user {}", report.id, data.rows.len(), clock.elapsed().as_millis(),
        actor.tenant, actor.user);
    txn.commit().await?;
    Ok(emitted)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn conditions_are_added_only_with_a_value() {
        let mut sql = Sql::new("t", "select 1 from t where tenant_id = $1");
        sql.and("a = ?", Some(Uuid::nil())).and("b = ?", None::<Uuid>).when(true, "c").and("d >= ?", Some("x"))
            .and_in("e", Some(&[Uuid::nil()][..])).and_in("f", None);
        assert_eq!(sql.text, "select 1 from t where tenant_id = $1 and a = $2 and c and d >= $3 and e in ($4)");
        assert_eq!(sql.args.len(), 4);
    }
}
