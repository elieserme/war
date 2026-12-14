pub mod catalog;
pub mod pdf;

use std::collections::HashMap;
use std::sync::Arc;
use std::time::{Duration as StdDuration, Instant};

use axum::{
    Json, Router,
    extract::{Path, Query, State},
    http::{HeaderMap, HeaderValue, StatusCode, header},
    response::{IntoResponse, Response},
    routing::get,
};
use chrono::{DateTime, NaiveDate, Utc};
use rust_decimal::Decimal;
use serde::Serialize;
use serde_json::{Map, Value};
use sqlx::PgPool;
use utoipa::ToSchema;
use uuid::Uuid;

use crate::AppState;
use crate::catalog::enums;
use crate::core::{
    auth::Caller,
    error::{AppError, AppResult},
    ids::{format_brl, now_utc, sao_paulo, today_brt},
};

use self::catalog::{all_reports, execute_report};
use self::pdf::{PdfHeader, render_pdf};

pub const MAX_PERIOD_DAYS: i64 = 366;
pub const VIEW_COST: &str = "products.view_cost";
pub const CASH_READ_ALL: &str = "cash_sessions.read_all";

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/reports", get(list_reports))
        .route("/v1/reports/{id}", get(emit_report))
}

// ---------------------------------------------------------------------------
// Catalog & Result Types
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ColKind {
    Text,
    Money,
    Quantity,
    Percent,
    Integer,
    Date,
    DateTime,
}

impl ColKind {
    pub fn as_str(self) -> &'static str {
        match self {
            Self::Text => "text",
            Self::Money => "money",
            Self::Quantity => "quantity",
            Self::Percent => "percent",
            Self::Integer => "integer",
            Self::Date => "date",
            Self::DateTime => "datetime",
        }
    }
}

#[derive(Debug, Clone, Copy)]
pub struct Column {
    pub key: &'static str,
    pub label: &'static str,
    pub kind: ColKind,
    pub sum: bool,
}

impl Column {
    pub const fn text(key: &'static str, label: &'static str) -> Self {
        Self { key, label, kind: ColKind::Text, sum: false }
    }
    pub const fn typed(key: &'static str, label: &'static str, kind: ColKind) -> Self {
        Self { key, label, kind, sum: false }
    }
    pub const fn money(key: &'static str, label: &'static str) -> Self {
        Self { key, label, kind: ColKind::Money, sum: true }
    }
    pub const fn summed(key: &'static str, label: &'static str, kind: ColKind) -> Self {
        Self { key, label, kind, sum: true }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ParamKind {
    Date,
    Month,
    Uuid,
    Enum,
    Boolean,
    Decimal,
}

impl ParamKind {
    pub fn as_str(self) -> &'static str {
        match self {
            Self::Date => "date",
            Self::Month => "month",
            Self::Uuid => "uuid",
            Self::Enum => "enum",
            Self::Boolean => "boolean",
            Self::Decimal => "decimal",
        }
    }
}

#[derive(Debug, Clone, Copy)]
pub struct ParamDef {
    pub name: &'static str,
    pub label: &'static str,
    pub kind: ParamKind,
    pub required: bool,
    pub default: Option<&'static str>,
    pub list: &'static [&'static str],
    pub enum_name: Option<&'static str>,
}

impl ParamDef {
    pub fn allowed_values(&self) -> Option<Vec<String>> {
        if let Some(en) = self.enum_name {
            for def in enums::ENUMS {
                if def.name == en {
                    return Some(def.options.iter().map(|o| o.value.to_string()).collect());
                }
            }
            return Some(Vec::new());
        }
        if !self.list.is_empty() {
            return Some(self.list.iter().map(|s| (*s).to_string()).collect());
        }
        None
    }
}

#[derive(Debug, Clone, Copy)]
pub enum ReportAccess {
    Permission(&'static str),
    WithCost(&'static str),
    CashSession,
}

#[derive(Debug, Clone, Copy)]
pub struct ReportDef {
    pub id: &'static str,
    pub title: &'static str,
    pub description: &'static str,
    pub file_name: &'static str,
    pub access: ReportAccess,
    pub landscape: bool,
    pub group: &'static str,
    pub columns: &'static [Column],
    pub params: &'static [ParamDef],
}

impl ReportDef {
    pub fn allowed(&self, caller: &Caller) -> bool {
        match self.access {
            ReportAccess::Permission(p) => caller.can(p),
            ReportAccess::WithCost(p) => caller.can(p) && caller.can(VIEW_COST),
            ReportAccess::CashSession => {
                caller.can(CASH_READ_ALL) || caller.can("cash_sessions.open")
            }
        }
    }

    pub fn permission_label(&self) -> Option<&'static str> {
        match self.access {
            ReportAccess::Permission(p) | ReportAccess::WithCost(p) => Some(p),
            ReportAccess::CashSession => None,
        }
    }
}

#[derive(Debug, Clone)]
pub enum Cell {
    Null,
    Text(String),
    Int(i64),
    Decimal(Decimal),
    Date(NaiveDate),
    DateTime(DateTime<Utc>),
    Uuid(Uuid),
    Bool(bool),
}

impl Cell {
    pub fn as_decimal(&self) -> Option<Decimal> {
        match self {
            Self::Decimal(d) => Some(*d),
            Self::Int(n) => Some(Decimal::from(*n)),
            _ => None,
        }
    }

    pub fn as_text(&self) -> String {
        match self {
            Self::Null => String::new(),
            Self::Text(s) => s.clone(),
            Self::Int(n) => n.to_string(),
            Self::Decimal(d) => d.normalize().to_string().replace('.', ","),
            Self::Date(d) => d.format("%d/%m/%Y").to_string(),
            Self::DateTime(dt) => dt
                .with_timezone(&sao_paulo())
                .format("%d/%m/%Y %H:%M")
                .to_string(),
            Self::Uuid(u) => u.to_string(),
            Self::Bool(b) => if *b { "Sim" } else { "Não" }.to_string(),
        }
    }

    pub fn to_json(&self) -> Value {
        match self {
            Self::Null => Value::Null,
            Self::Text(s) => Value::String(s.clone()),
            Self::Int(n) => Value::from(*n),
            Self::Decimal(d) => Value::String(d.normalize().to_string()),
            Self::Date(d) => Value::String(d.format("%Y-%m-%d").to_string()),
            Self::DateTime(dt) => Value::String(dt.to_rfc3339()),
            Self::Uuid(u) => Value::String(u.to_string()),
            Self::Bool(b) => Value::Bool(*b),
        }
    }
}

impl From<String> for Cell {
    fn from(v: String) -> Self { Self::Text(v) }
}
impl From<&str> for Cell {
    fn from(v: &str) -> Self { Self::Text(v.to_string()) }
}
impl From<Option<String>> for Cell {
    fn from(v: Option<String>) -> Self {
        v.map(Self::Text).unwrap_or(Self::Null)
    }
}
impl From<i64> for Cell {
    fn from(v: i64) -> Self { Self::Int(v) }
}
impl From<Decimal> for Cell {
    fn from(v: Decimal) -> Self { Self::Decimal(v) }
}
impl From<Option<Decimal>> for Cell {
    fn from(v: Option<Decimal>) -> Self {
        v.map(Self::Decimal).unwrap_or(Self::Null)
    }
}
impl From<NaiveDate> for Cell {
    fn from(v: NaiveDate) -> Self { Self::Date(v) }
}
impl From<Option<NaiveDate>> for Cell {
    fn from(v: Option<NaiveDate>) -> Self {
        v.map(Self::Date).unwrap_or(Self::Null)
    }
}
impl From<DateTime<Utc>> for Cell {
    fn from(v: DateTime<Utc>) -> Self { Self::DateTime(v) }
}
impl From<Option<DateTime<Utc>>> for Cell {
    fn from(v: Option<DateTime<Utc>>) -> Self {
        v.map(Self::DateTime).unwrap_or(Self::Null)
    }
}
impl From<Uuid> for Cell {
    fn from(v: Uuid) -> Self { Self::Uuid(v) }
}
impl From<bool> for Cell {
    fn from(v: bool) -> Self { Self::Bool(v) }
}

#[derive(Debug, Clone, Default)]
pub struct ReportRow {
    keys: Vec<String>,
    values: HashMap<String, Cell>,
}

impl ReportRow {
    pub fn new() -> Self {
        Self::default()
    }

    pub fn with(mut self, key: &str, value: impl Into<Cell>) -> Self {
        self.set(key, value);
        self
    }

    pub fn set(&mut self, key: &str, value: impl Into<Cell>) {
        if !self.values.contains_key(key) {
            self.keys.push(key.to_string());
        }
        self.values.insert(key.to_string(), value.into());
    }

    pub fn get(&self, key: &str) -> Option<&Cell> {
        self.values.get(key)
    }

    pub fn to_json(&self) -> Value {
        let mut map = Map::with_capacity(self.keys.len());
        for k in &self.keys {
            if let Some(v) = self.values.get(k) {
                map.insert(k.clone(), v.to_json());
            }
        }
        Value::Object(map)
    }
}

pub struct ReportData {
    pub columns: Vec<Column>,
    pub rows: Vec<ReportRow>,
    pub notes: Vec<String>,
}

impl ReportData {
    pub fn new(columns: Vec<Column>, rows: Vec<ReportRow>) -> Self {
        Self {
            columns,
            rows,
            notes: Vec::new(),
        }
    }
}

pub struct TotalEntry {
    pub key: String,
    pub value: Cell,
}

#[derive(Debug, Clone)]
pub enum ParamValue {
    Date(NaiveDate),
    Uuid(Uuid),
    Bool(bool),
    Decimal(Decimal),
    Text(String),
}

pub struct ReportContext<'a> {
    pub db: &'a PgPool,
    pub caller: &'a Caller,
    pub tenant: &'a str,
    pub params: HashMap<String, ParamValue>,
    pub filters: Vec<String>,
}

impl<'a> ReportContext<'a> {
    pub fn date(&self, name: &str) -> Option<NaiveDate> {
        match self.params.get(name) {
            Some(ParamValue::Date(d)) => Some(*d),
            _ => None,
        }
    }

    pub fn uuid(&self, name: &str) -> Option<Uuid> {
        match self.params.get(name) {
            Some(ParamValue::Uuid(u)) => Some(*u),
            _ => None,
        }
    }

    pub fn bool_val(&self, name: &str) -> Option<bool> {
        match self.params.get(name) {
            Some(ParamValue::Bool(b)) => Some(*b),
            _ => None,
        }
    }

    pub fn decimal(&self, name: &str) -> Option<Decimal> {
        match self.params.get(name) {
            Some(ParamValue::Decimal(d)) => Some(*d),
            _ => None,
        }
    }

    pub fn text(&self, name: &str) -> Option<&str> {
        match self.params.get(name) {
            Some(ParamValue::Text(s)) => Some(s.as_str()),
            _ => None,
        }
    }

    pub fn add_filter(&mut self, label: &str, value: impl AsRef<str>) {
        let v = value.as_ref().trim();
        if !v.is_empty() {
            self.filters.push(format!("{label}: {v}"));
        }
    }

    pub fn store_scope(&self) -> Option<Vec<Uuid>> {
        self.caller.store_scope().map(|s| s.to_vec())
    }

    pub fn require_store_param(&self) -> AppResult<Option<Uuid>> {
        if let Some(sid) = self.uuid("storeId") {
            if !self.caller.allowed_store(sid) {
                return Err(AppError::forbidden(
                    "store_forbidden",
                    "Você não tem acesso a esta loja.",
                ));
            }
            return Ok(Some(sid));
        }
        Ok(None)
    }

    pub async fn lookup_name(&self, table: &str, id: Uuid) -> Option<String> {
        let sql = format!("SELECT name FROM public.{table} WHERE tenant_id = $1 AND id = $2");
        sqlx::query_scalar(&sql)
            .bind(self.tenant)
            .bind(id)
            .fetch_optional(self.db)
            .await
            .ok()
            .flatten()
    }
}

// ---------------------------------------------------------------------------
// Number Formatting & CSV Formula Neutralization
// ---------------------------------------------------------------------------

fn grouped_pt(value: Decimal, decimals: u32, trim_zeros: bool) -> String {
    let rounded = value.round_dp(decimals);
    let neg = rounded.is_sign_negative() && !rounded.is_zero();
    let abs = rounded.abs();
    let fixed = format!("{abs:.prec$}", prec = decimals as usize);
    let (whole, frac_raw) = fixed.split_once('.').unwrap_or((&fixed, ""));
    let frac = if trim_zeros {
        frac_raw.trim_end_matches('0')
    } else {
        frac_raw
    };
    let mut out = String::with_capacity(whole.len() + whole.len() / 3 + frac.len() + 3);
    if neg {
        out.push('-');
    }
    for (i, ch) in whole.chars().enumerate() {
        if i > 0 && (whole.len() - i) % 3 == 0 {
            out.push('.');
        }
        out.push(ch);
    }
    if !frac.is_empty() {
        out.push(',');
        out.push_str(frac);
    }
    out
}

pub fn format_number(n: Decimal, kind: ColKind) -> String {
    match kind {
        ColKind::Money => format_brl(n),
        ColKind::Percent => format!("{}%", grouped_pt(n, 2, false)),
        ColKind::Integer => grouped_pt(n, 0, false),
        _ => grouped_pt(n, 3, true),
    }
}

pub fn format_cell(cell: &Cell, kind: ColKind) -> String {
    match cell {
        Cell::Decimal(d) => format_number(*d, kind),
        Cell::Int(n) => grouped_pt(Decimal::from(*n), 0, false),
        _ => cell.as_text(),
    }
}

fn is_plain_signed_number(s: &str) -> bool {
    let bytes = s.as_bytes();
    if bytes.len() < 2 {
        return false;
    }
    let mut digits = false;
    for (i, &c) in bytes.iter().enumerate().skip(1) {
        if c.is_ascii_digit() {
            digits = true;
        } else if c == b',' || c == b'.' || (c == b'%' && i == bytes.len() - 1) {
            continue;
        } else {
            return false;
        }
    }
    digits
}

/// Neutralizes spreadsheet formula injection (leading `=`, `+`, `-`, `@`, `\t`, `\r`)
/// while leaving plain signed numbers (`-123,45`) untouched.
pub fn csv_safe(v: &str) -> String {
    let Some(first) = v.bytes().next() else {
        return String::new();
    };
    match first {
        b'=' | b'@' | b'\t' | b'\r' => format!("'{v}"),
        b'+' | b'-' => {
            if is_plain_signed_number(v) {
                v.to_string()
            } else {
                format!("'{v}")
            }
        }
        _ => v.to_string(),
    }
}

pub fn csv_line(out: &mut String, values: &[String]) {
    for (i, raw) in values.iter().enumerate() {
        if i > 0 {
            out.push(';');
        }
        let safe = csv_safe(raw);
        if safe.contains([';', '"', '\n', '\r']) {
            out.push('"');
            out.push_str(&safe.replace('"', "\"\""));
            out.push('"');
        } else {
            out.push_str(&safe);
        }
    }
    out.push_str("\r\n");
}

pub fn render_csv(report: &ReportDef, data: &ReportData) -> Vec<u8> {
    let mut out = String::with_capacity(4096);
    out.push('\u{FEFF}');
    let mut header = Vec::new();
    if !report.group.is_empty() {
        header.push(report.group.to_string());
    }
    for c in &data.columns {
        header.push(c.label.to_string());
    }
    csv_line(&mut out, &header);

    for row in &data.rows {
        let mut cells = Vec::with_capacity(header.len());
        if !report.group.is_empty() {
            cells.push(row.get("group").map(Cell::as_text).unwrap_or_default());
        }
        for c in &data.columns {
            cells.push(row.get(c.key).map(Cell::as_text).unwrap_or_default());
        }
        csv_line(&mut out, &cells);
    }
    out.into_bytes()
}

pub fn compute_totals(data: &ReportData) -> Vec<TotalEntry> {
    let mut totals = vec![TotalEntry {
        key: "count".to_string(),
        value: Cell::Int(data.rows.len() as i64),
    }];
    for col in &data.columns {
        if !col.sum {
            continue;
        }
        let mut sum = Decimal::ZERO;
        for row in &data.rows {
            if let Some(n) = row.get(col.key).and_then(Cell::as_decimal) {
                sum += n;
            }
        }
        let val = if col.kind == ColKind::Integer {
            Cell::Int(sum.trunc().try_into().unwrap_or(0))
        } else if col.kind == ColKind::Money {
            Cell::Decimal(sum.round_dp(2))
        } else {
            Cell::Decimal(sum.round_dp(4))
        };
        totals.push(TotalEntry {
            key: col.key.to_string(),
            value: val,
        });
    }
    totals
}

// ---------------------------------------------------------------------------
// OpenAPI Response Schemas
// ---------------------------------------------------------------------------

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ReportColumnView {
    pub key: String,
    pub label: String,
    #[serde(rename = "type")]
    pub kind: String,
    pub sum: bool,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ReportParamView {
    pub name: String,
    pub label: String,
    #[serde(rename = "type")]
    pub kind: String,
    pub required: bool,
    pub default_value: Option<String>,
    pub values: Option<Vec<String>>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ReportCatalogEntryView {
    pub id: String,
    pub title: String,
    pub description: String,
    pub permission: Option<String>,
    pub orientation: &'static str,
    pub params: Vec<ReportParamView>,
    pub columns: Vec<ReportColumnView>,
    pub formats: Vec<&'static str>,
}

#[derive(Debug, Clone, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ReportJsonResponse {
    pub report: String,
    pub title: String,
    pub filters: Vec<String>,
    pub columns: Vec<ReportColumnView>,
    pub rows: Vec<Value>,
    pub totals: Value,
    pub notes: Vec<String>,
    pub generated_at: DateTime<Utc>,
}

// ---------------------------------------------------------------------------
// Handlers
// ---------------------------------------------------------------------------

#[utoipa::path(
    get,
    path = "/v1/reports",
    tag = "Reports",
    responses((status = 200, body = Vec<ReportCatalogEntryView>)),
    security(("Bearer" = []))
)]
pub async fn list_reports(caller: Caller) -> AppResult<Json<Vec<ReportCatalogEntryView>>> {
    let _tenant = caller.active_company()?;
    let entries = all_reports()
        .iter()
        .filter(|r| r.allowed(&caller))
        .map(|r| ReportCatalogEntryView {
            id: r.id.to_string(),
            title: r.title.to_string(),
            description: r.description.to_string(),
            permission: r.permission_label().map(ToOwned::to_owned),
            orientation: if r.landscape { "landscape" } else { "portrait" },
            params: r
                .params
                .iter()
                .map(|p| ReportParamView {
                    name: p.name.to_string(),
                    label: p.label.to_string(),
                    kind: p.kind.as_str().to_string(),
                    required: p.required,
                    default_value: p.default.map(ToOwned::to_owned),
                    values: p.allowed_values(),
                })
                .collect(),
            columns: r
                .columns
                .iter()
                .map(|c| ReportColumnView {
                    key: c.key.to_string(),
                    label: c.label.to_string(),
                    kind: c.kind.as_str().to_string(),
                    sum: c.sum,
                })
                .collect(),
            formats: vec!["json", "csv", "pdf"],
        })
        .collect();
    Ok(Json(entries))
}

fn resolve_format(raw: Option<&str>, accept: &str) -> AppResult<&'static str> {
    let trimmed = raw.map(str::trim).unwrap_or("");
    if trimmed.is_empty() {
        if accept.contains("application/pdf") {
            return Ok("pdf");
        }
        if accept.contains("text/csv") {
            return Ok("csv");
        }
        return Ok("json");
    }
    match trimmed {
        "json" => Ok("json"),
        "csv" => Ok("csv"),
        "pdf" => Ok("pdf"),
        _ => Err(AppError::invalid("format", "Use json, csv ou pdf.")),
    }
}

fn parse_params(
    report: &ReportDef,
    raw_query: &HashMap<String, String>,
) -> AppResult<HashMap<String, ParamValue>> {
    let mut out = HashMap::new();
    for p in report.params {
        let mut raw = raw_query
            .get(p.name)
            .map(|s| s.trim())
            .unwrap_or("");
        if raw.is_empty() {
            if let Some(def) = p.default {
                raw = def;
            }
        }
        if raw.is_empty() {
            if p.required {
                return Err(AppError::invalid(p.name, "Obrigatório."));
            }
            continue;
        }
        match p.kind {
            ParamKind::Date => {
                let d = NaiveDate::parse_from_str(raw, "%Y-%m-%d")
                    .map_err(|_| AppError::invalid(p.name, "Valor inválido."))?;
                out.insert(p.name.to_string(), ParamValue::Date(d));
            }
            ParamKind::Month => {
                let text = format!("{raw}-01");
                let d = NaiveDate::parse_from_str(&text, "%Y-%m-%d")
                    .map_err(|_| AppError::invalid(p.name, "Valor inválido."))?;
                out.insert(p.name.to_string(), ParamValue::Date(d));
            }
            ParamKind::Uuid => {
                if raw.len() != 36 {
                    return Err(AppError::invalid(p.name, "Valor inválido."));
                }
                let u = Uuid::parse_str(raw)
                    .map_err(|_| AppError::invalid(p.name, "Valor inválido."))?;
                out.insert(p.name.to_string(), ParamValue::Uuid(u));
            }
            ParamKind::Boolean => match raw {
                "true" => {
                    out.insert(p.name.to_string(), ParamValue::Bool(true));
                }
                "false" => {
                    out.insert(p.name.to_string(), ParamValue::Bool(false));
                }
                _ => return Err(AppError::invalid(p.name, "Valor inválido.")),
            },
            ParamKind::Decimal => {
                let d = Decimal::from_str_exact(raw)
                    .map_err(|_| AppError::invalid(p.name, "Valor inválido."))?;
                out.insert(p.name.to_string(), ParamValue::Decimal(d));
            }
            ParamKind::Enum => {
                let allowed = p.allowed_values().unwrap_or_default();
                if !allowed.iter().any(|a| a == raw) {
                    return Err(AppError::invalid(
                        p.name,
                        format!("Use {}.", allowed.join(", ")),
                    ));
                }
                out.insert(p.name.to_string(), ParamValue::Text(raw.to_string()));
            }
        }
    }

    if let (Some(ParamValue::Date(from)), Some(ParamValue::Date(to))) =
        (out.get("dateFrom"), out.get("dateTo"))
    {
        if to < from {
            return Err(AppError::invalid(
                "dateTo",
                "A data final deve ser depois da inicial.",
            ));
        }
        if (*to - *from).num_days() >= MAX_PERIOD_DAYS {
            return Err(AppError::invalid(
                "dateTo",
                format!("O período é de no máximo {MAX_PERIOD_DAYS} dias."),
            ));
        }
    }
    Ok(out)
}

fn format_cnpj(id: &str) -> String {
    if id.len() == 14 {
        format!(
            "{}.{}.{}/{}-{}",
            &id[..2],
            &id[2..5],
            &id[5..8],
            &id[8..12],
            &id[12..]
        )
    } else {
        id.to_string()
    }
}

fn download_response(
    body: Vec<u8>,
    content_type: &'static str,
    report: &ReportDef,
    ctx: &ReportContext<'_>,
    ext: &str,
) -> Response {
    let suffix = match (ctx.date("dateFrom"), ctx.date("dateTo"), ctx.date("month")) {
        (Some(from), Some(to), _) => {
            format!("{}-a-{}", from.format("%Y-%m-%d"), to.format("%Y-%m-%d"))
        }
        (_, _, Some(m)) => m.format("%Y-%m").to_string(),
        _ => today_brt().format("%Y-%m-%d").to_string(),
    };
    let mut headers = HeaderMap::new();
    headers.insert(header::CONTENT_TYPE, HeaderValue::from_static(content_type));
    if let Ok(cd) = HeaderValue::from_str(&format!(
        "attachment; filename=\"{}-{suffix}.{ext}\"",
        report.file_name
    )) {
        headers.insert(header::CONTENT_DISPOSITION, cd);
    }
    headers.insert(header::CACHE_CONTROL, HeaderValue::from_static("no-store"));
    (StatusCode::OK, headers, body).into_response()
}

#[utoipa::path(
    get,
    path = "/v1/reports/{id}",
    tag = "Reports",
    params(("id" = String, Path, description = "Identificador do relatório")),
    responses((status = 200, body = ReportJsonResponse)),
    security(("Bearer" = []))
)]
pub async fn emit_report(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    headers: HeaderMap,
    Path(id): Path<String>,
    Query(raw_query): Query<HashMap<String, String>>,
) -> AppResult<Response> {
    let tenant = caller.active_company()?;
    let report = all_reports()
        .iter()
        .find(|r| r.id == id)
        .ok_or_else(AppError::not_found)?;

    if !report.allowed(&caller) {
        let perm = report.permission_label().unwrap_or("cash_sessions.open");
        return Err(AppError::forbidden(
            "forbidden",
            format!("Permissão necessária: {perm}"),
        ));
    }

    let accept = headers
        .get(header::ACCEPT)
        .and_then(|v| v.to_str().ok())
        .unwrap_or("");
    let format = resolve_format(raw_query.get("format").map(String::as_str), accept)?;
    let params = parse_params(report, &raw_query)?;

    let started = Instant::now();
    let timeout = StdDuration::from_secs(state.settings.report_timeout_seconds.max(1));

    let mut rctx = ReportContext {
        db: &state.db,
        caller: &caller,
        tenant,
        params,
        filters: Vec::new(),
    };

    let data = tokio::time::timeout(timeout, execute_report(report.id, &mut rctx))
        .await
        .map_err(|_| {
            AppError::unavailable("O relatório demorou demais para ser gerado; restrinja os filtros.")
        })??;

    if data.rows.len() > state.settings.report_max_rows {
        return Err(AppError::problem(
            StatusCode::UNPROCESSABLE_ENTITY,
            "report_too_large",
            "Relatório muito grande",
            format!(
                "O relatório passa de {} linhas; restrinja os filtros.",
                state.settings.report_max_rows
            ),
        ));
    }

    let mut filters = Vec::new();
    let from = rctx.date("dateFrom");
    let to = rctx.date("dateTo");
    if from.is_some() || to.is_some() {
        let show = |d: Option<NaiveDate>| {
            d.map(|v| v.format("%d/%m/%Y").to_string())
                .unwrap_or_else(|| "…".to_string())
        };
        filters.push(format!("Período: {} a {}", show(from), show(to)));
    }
    filters.extend(rctx.filters.iter().cloned());

    let totals = compute_totals(&data);
    tracing::info!(
        report = report.id,
        format,
        rows = data.rows.len(),
        ms = started.elapsed().as_millis() as u64,
        tenant,
        user = %caller.user_id,
        "report generated"
    );

    match format {
        "csv" => {
            let bytes = render_csv(report, &data);
            return Ok(download_response(
                bytes,
                "text/csv; charset=UTF-8",
                report,
                &rctx,
                "csv",
            ));
        }
        "pdf" => {
            let permit = tokio::time::timeout(timeout, state.report_permits.acquire())
                .await
                .map_err(|_| {
                    AppError::unavailable(
                        "Muitos relatórios sendo gerados; tente de novo em instantes.",
                    )
                })?
                .map_err(|_| AppError::unavailable("Serviço indisponível."))?;

            let (company_id, legal, trade, logo_path): (String, String, Option<String>, Option<String>) =
                sqlx::query_as(
                    "SELECT id, legal_name, trade_name, logo_path FROM public.company WHERE id = $1",
                )
                .bind(tenant)
                .fetch_one(&state.db)
                .await?;
            let user_name: Option<String> =
                sqlx::query_scalar("SELECT name FROM public.custom_user WHERE id = $1")
                    .bind(caller.user_id)
                    .fetch_optional(&state.db)
                    .await?;
            let logo = match logo_path {
                Some(ref key) => state.images.storage.get(key).await.ok().flatten(),
                None => None,
            };
            let company_name = trade
                .as_deref()
                .map(str::trim)
                .filter(|s| !s.is_empty())
                .unwrap_or(&legal)
                .to_string();
            let pdf_header = PdfHeader {
                company_name,
                company_cnpj: format_cnpj(&company_id),
                logo,
                title: report.title.to_string(),
                filters: filters.join(" · "),
                generated_at: now_utc(),
                generated_by: user_name,
            };

            let bytes = render_pdf(report, &data, &totals, &pdf_header);
            drop(permit);
            return Ok(download_response(
                bytes,
                "application/pdf",
                report,
                &rctx,
                "pdf",
            ));
        }
        _ => {}
    }

    let mut totals_map = Map::new();
    for t in totals {
        totals_map.insert(t.key, t.value.to_json());
    }
    let cols = data
        .columns
        .iter()
        .map(|c| ReportColumnView {
            key: c.key.to_string(),
            label: c.label.to_string(),
            kind: c.kind.as_str().to_string(),
            sum: c.sum,
        })
        .collect();
    let rows = data.rows.iter().map(ReportRow::to_json).collect();

    Ok(Json(ReportJsonResponse {
        report: report.id.to_string(),
        title: report.title.to_string(),
        filters,
        columns: cols,
        rows,
        totals: Value::Object(totals_map),
        notes: data.notes,
        generated_at: now_utc(),
    })
    .into_response())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn csv_formula_neutralization_matches_go() {
        assert_eq!(csv_safe("=SUM(A1:A2)"), "'=SUM(A1:A2)");
        assert_eq!(csv_safe("@cmd"), "'@cmd");
        assert_eq!(csv_safe("+cmd"), "'+cmd");
        assert_eq!(csv_safe("-cmd"), "'-cmd");
        assert_eq!(csv_safe("-123,45"), "-123,45");
        assert_eq!(csv_safe("+10,5%"), "+10,5%");
        assert_eq!(csv_safe("normal"), "normal");
    }

    #[test]
    fn pdf_renderer_produces_valid_pdf_header_and_eof() {
        let def = &all_reports()[0];
        let mut data = ReportData::new(
            def.columns.to_vec(),
            vec![
                ReportRow::new()
                    .with("sku", "SKU-1")
                    .with("name", "Produto Teste Ação")
                    .with("category", "Peças")
                    .with("unit", "UN")
                    .with("salePrice", Decimal::new(12500, 2)),
            ],
        );
        data.notes.push("Observação de teste.".into());
        let totals = compute_totals(&data);
        let header = PdfHeader {
            company_name: "Empresa Teste Ltda".into(),
            company_cnpj: "12.345.678/0001-95".into(),
            logo: None,
            title: def.title.into(),
            filters: "Somente ativos".into(),
            generated_at: now_utc(),
            generated_by: Some("Operador".into()),
        };
        let bytes = render_pdf(def, &data, &totals, &header);
        assert!(bytes.starts_with(b"%PDF-1.4\n"));
        assert!(bytes.ends_with(b"%%EOF\n"));
    }
}
