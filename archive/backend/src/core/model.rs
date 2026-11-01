//! The records of the company, described by their fields (Spec), so one generic CRUD
//! (resource.rs) reads, checks, stores, answers and audits all of them. A field has a JSON
//! name, a column, a kind, the Bean Validation rules of the Java models, a transform applied
//! before the checks (upper case names, CNPJ without punctuation) and a default.

use chrono::{DateTime, NaiveDate, Utc};
use rust_decimal::Decimal;
use serde_json::{Map, Value};
use sqlx::postgres::PgRow;
use sqlx::{Postgres, QueryBuilder, Row};
use uuid::Uuid;

use super::documents;
use super::json;
use super::problem::{ApiError, ApiResult, Errors, Problem};
use super::validation::{self, Rule};

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Kind {
    Text,
    Uuid,
    Bool,
    /// int2, int4 and int8: the column type is cast by the database
    SmallInt,
    Int,
    BigInt,
    /// numeric with this scale, answered as a string with it
    Decimal(u32),
    Date,
    Instant,
    TextList,
    UuidList,
    /// jsonb, checked by the hooks of the resource
    Json,
}

impl Kind {
    fn described(&self) -> &'static str {
        match self {
            Kind::Text => "um texto",
            Kind::Uuid => "um UUID",
            Kind::Bool => "true ou false",
            Kind::SmallInt | Kind::Int | Kind::BigInt => "um número inteiro",
            Kind::Decimal(_) => "um número",
            Kind::Date => "uma data (aaaa-mm-dd)",
            Kind::Instant => "um instante (ISO 8601)",
            Kind::TextList => "uma lista de textos",
            Kind::UuidList => "uma lista de UUIDs",
            Kind::Json => "um valor JSON",
        }
    }

    pub fn is_list(&self) -> bool {
        matches!(self, Kind::TextList | Kind::UuidList | Kind::Json)
    }
}

/// A value of a field
#[derive(Clone, Debug, PartialEq)]
pub enum Val {
    Null,
    Text(String),
    Uuid(Uuid),
    Bool(bool),
    Int(i64),
    Decimal(Decimal),
    Date(NaiveDate),
    Instant(DateTime<Utc>),
    TextList(Vec<String>),
    UuidList(Vec<Uuid>),
    Json(Value),
}

impl Val {
    pub fn is_null(&self) -> bool {
        matches!(self, Val::Null)
    }

    pub fn as_text(&self) -> Option<&str> {
        match self {
            Val::Text(text) => Some(text),
            _ => None,
        }
    }

    pub fn as_uuid(&self) -> Option<Uuid> {
        match self {
            Val::Uuid(id) => Some(*id),
            _ => None,
        }
    }

    pub fn as_bool(&self) -> Option<bool> {
        match self {
            Val::Bool(value) => Some(*value),
            _ => None,
        }
    }

    pub fn as_int(&self) -> Option<i64> {
        match self {
            Val::Int(value) => Some(*value),
            _ => None,
        }
    }

    pub fn as_decimal(&self) -> Option<Decimal> {
        match self {
            Val::Decimal(value) => Some(*value),
            _ => None,
        }
    }

    /// The value as the API writes it
    pub fn to_json(&self, kind: Kind) -> Value {
        match self {
            Val::Null => Value::Null,
            Val::Text(text) => Value::String(text.clone()),
            Val::Uuid(id) => Value::String(id.to_string()),
            Val::Bool(value) => Value::Bool(*value),
            Val::Int(value) => Value::from(*value),
            Val::Decimal(value) => match kind {
                Kind::Decimal(scale) => Value::String(json::decimal(value, scale)),
                _ => Value::String(value.to_string()),
            },
            Val::Date(date) => Value::String(date.format("%Y-%m-%d").to_string()),
            Val::Instant(at) => Value::String(json::instant(at)),
            Val::TextList(list) => Value::Array(list.iter().cloned().map(Value::String).collect()),
            Val::UuidList(list) => Value::Array(
                list.iter()
                    .map(|id| Value::String(id.to_string()))
                    .collect(),
            ),
            Val::Json(value) => value.clone(),
        }
    }
}

impl From<Option<String>> for Val {
    fn from(value: Option<String>) -> Self {
        value.map(Val::Text).unwrap_or(Val::Null)
    }
}

impl From<Option<Uuid>> for Val {
    fn from(value: Option<Uuid>) -> Self {
        value.map(Val::Uuid).unwrap_or(Val::Null)
    }
}

/// What the setter of the Java model did to a value, before the checks
#[derive(Clone, Copy, Debug)]
pub enum Transform {
    None,
    /// Names are kept and answered in upper case (02 §7.1)
    Upper,
    /// Codes: trimmed and in upper case
    TrimUpper,
    /// Optional e-mails: trimmed, lower case, blank as null
    Email,
    /// CNPJ without punctuation, blank as null
    Cnpj,
    /// Documents and CEP: digits (and the letters of the CNPJ), blank as null
    Digits,
    /// Optional texts: trimmed, blank as null
    BlankNull,
    /// Codes that may be absent: trimmed, upper case, blank as null
    UpperOrNull,
}

/// The value of a field absent from the body
#[derive(Clone, Copy, Debug)]
pub enum Default {
    Null,
    Bool(bool),
    Int(i64),
    Decimal(&'static str),
    Text(&'static str),
    Today,
    EmptyList,
    Json(&'static str),
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum Mode {
    /// Taken from the body and answered
    ReadWrite,
    /// Answered, ignored in the body (kept by the API: isSystem, averageCost)
    ReadOnly,
    /// Stored and audited, never in the API (the key of an image)
    Hidden,
    /// Answered, ignored in the body and not kept in the history (a balance)
    Derived,
}

#[derive(Clone, Copy, Debug)]
pub struct Field {
    pub name: &'static str,
    pub column: &'static str,
    pub kind: Kind,
    /// A value type of the Java model (bool, int, decimal): a null in the body is refused
    pub required_value: bool,
    pub rules: &'static [Rule],
    pub transform: Transform,
    pub default: Default,
    pub mode: Mode,
    /// A description for the OpenAPI document
    pub doc: Option<&'static str>,
}

pub const fn field(name: &'static str, column: &'static str, kind: Kind) -> Field {
    Field {
        name,
        column,
        kind,
        required_value: false,
        rules: &[],
        transform: Transform::None,
        default: Default::Null,
        mode: Mode::ReadWrite,
        doc: None,
    }
}

impl Field {
    pub const fn rules(mut self, rules: &'static [Rule]) -> Self {
        self.rules = rules;
        self
    }

    pub const fn transform(mut self, transform: Transform) -> Self {
        self.transform = transform;
        self
    }

    /// A value type with its default: absent takes it, null is refused
    pub const fn value(mut self, default: Default) -> Self {
        self.default = default;
        self.required_value = true;
        self
    }

    /// A nullable field with a default when absent
    pub const fn or(mut self, default: Default) -> Self {
        self.default = default;
        self
    }

    pub const fn mode(mut self, mode: Mode) -> Self {
        self.mode = mode;
        self
    }

    pub const fn doc(mut self, doc: &'static str) -> Self {
        self.doc = Some(doc);
        self
    }

    pub fn default_value(&self) -> Val {
        match self.default {
            Default::Null => Val::Null,
            Default::Bool(value) => Val::Bool(value),
            Default::Int(value) => Val::Int(value),
            Default::Decimal(text) => Val::Decimal(text.parse().unwrap_or_default()),
            Default::Text(text) => Val::Text(text.to_string()),
            Default::Today => Val::Date(super::ids::today()),
            Default::EmptyList => match self.kind {
                Kind::UuidList => Val::UuidList(vec![]),
                Kind::Json => Val::Json(Value::Array(vec![])),
                _ => Val::TextList(vec![]),
            },
            Default::Json(text) => Val::Json(serde_json::from_str(text).unwrap_or(Value::Null)),
        }
    }

    pub fn answered(&self) -> bool {
        self.mode != Mode::Hidden
    }

    pub fn audited(&self) -> bool {
        self.mode != Mode::Derived
    }

    pub fn from_body(&self) -> bool {
        self.mode == Mode::ReadWrite
    }

    /// Reads the value of a JSON body: 400 when it is not of the kind
    pub fn read(&self, value: Option<&Value>, path: &str) -> ApiResult<Val> {
        let Some(value) = value else {
            return Ok(self.default_value());
        };
        if value.is_null() {
            if self.required_value {
                return Err(bad_json(path, self.kind));
            }
            return Ok(match self.default {
                // A null list is an empty one (the setters of the Java models)
                Default::EmptyList => self.default_value(),
                _ => Val::Null,
            });
        }
        read_kind(self.kind, value).ok_or_else(|| bad_json(path, self.kind))
    }

    pub fn apply(&self, value: Val) -> Val {
        let text = match value {
            Val::Text(text) => text,
            other => return other,
        };
        match self.transform {
            Transform::None => Val::Text(text),
            Transform::Upper => Val::Text(text.to_uppercase()),
            Transform::TrimUpper => Val::Text(text.trim().to_uppercase()),
            Transform::Email => blank_null(text.trim().to_lowercase()),
            Transform::Cnpj => {
                if text.trim().is_empty() {
                    Val::Null
                } else {
                    Val::Text(documents::normalize_cnpj(&text))
                }
            }
            Transform::Digits => documents::digits(&text).map(Val::Text).unwrap_or(Val::Null),
            Transform::BlankNull => blank_null(text.trim().to_string()),
            Transform::UpperOrNull => blank_null(text.trim().to_uppercase()),
        }
    }
}

fn blank_null(text: String) -> Val {
    if text.is_empty() {
        Val::Null
    } else {
        Val::Text(text)
    }
}

pub fn bad_json(path: &str, kind: Kind) -> ApiError {
    Problem::bad_request(format!(
        "JSON inválido: o valor de '{path}' deve ser {}.",
        kind.described()
    ))
    .into()
}

/// A JSON value of a kind, None when it is not of it
pub fn read_kind(kind: Kind, value: &Value) -> Option<Val> {
    Some(match kind {
        Kind::Text => Val::Text(value.as_str()?.to_string()),
        Kind::Uuid => Val::Uuid(parse_uuid(value.as_str()?)?),
        Kind::Bool => Val::Bool(value.as_bool()?),
        Kind::SmallInt | Kind::Int | Kind::BigInt => {
            let number = match value {
                Value::Number(number) => number.as_i64()?,
                // Numbers are taken from strings too (AllowReadingFromString)
                Value::String(text) => text.trim().parse::<i64>().ok()?,
                _ => return None,
            };
            let (min, max) = match kind {
                Kind::SmallInt => (i16::MIN as i64, i16::MAX as i64),
                Kind::Int => (i32::MIN as i64, i32::MAX as i64),
                _ => (i64::MIN, i64::MAX),
            };
            if number < min || number > max {
                return None;
            }
            Val::Int(number)
        }
        Kind::Decimal(_) => Val::Decimal(json::parse_decimal(value)?),
        Kind::Date => Val::Date(json::parse_date(value.as_str()?)?),
        Kind::Instant => Val::Instant(json::parse_instant(value.as_str()?)?),
        Kind::TextList => Val::TextList(
            value
                .as_array()?
                .iter()
                .map(|each| each.as_str().map(str::to_string))
                .collect::<Option<Vec<_>>>()?,
        ),
        Kind::UuidList => Val::UuidList(
            value
                .as_array()?
                .iter()
                .map(|each| each.as_str().and_then(parse_uuid))
                .collect::<Option<Vec<_>>>()?,
        ),
        Kind::Json => Val::Json(value.clone()),
    })
}

/// A UUID in its standard form of 36 characters
pub fn parse_uuid(text: &str) -> Option<Uuid> {
    if text.len() != 36 {
        return None;
    }
    Uuid::parse_str(text).ok()
}

/// A collection of rows kept with their record (the models of a brand, the items of an order)
#[derive(Debug)]
pub struct Child {
    pub name: &'static str,
    pub table: &'static str,
    /// The column pointing at the record
    pub parent_column: &'static str,
    /// The order of the rows, as SQL (the @OrderBy of the Java model)
    pub order: &'static str,
    pub fields: &'static [Field],
    /// Rules of the list itself (Size(max = 50))
    pub rules: &'static [Rule],
}

/// A row of a child collection; id None when new
#[derive(Clone, Debug, PartialEq)]
pub struct ChildRecord {
    pub id: Option<Uuid>,
    pub values: Vec<Val>,
}

impl Child {
    pub fn index(&self, name: &str) -> usize {
        self.fields
            .iter()
            .position(|f| f.name == name)
            .unwrap_or_else(|| panic!("no field {name} in {}", self.name))
    }

    /// The rows of a JSON list (a missing or null list is empty): 400 when it does not parse
    pub fn read(&self, value: Option<&Value>) -> ApiResult<Vec<ChildRecord>> {
        let list = match value {
            None | Some(Value::Null) => return Ok(vec![]),
            Some(Value::Array(list)) => list,
            Some(_) => {
                return Err(Problem::bad_request(format!(
                    "JSON inválido: o valor de '{}' deve ser uma lista.",
                    self.name
                ))
                .into());
            }
        };
        let mut rows = Vec::with_capacity(list.len());
        for (n, item) in list.iter().enumerate() {
            let path = format!("{}[{n}]", self.name);
            let item = item.as_object().ok_or_else(|| {
                Problem::bad_request(format!("JSON inválido: '{path}' deve ser um objeto."))
            })?;
            let id = match item.get("id") {
                None | Some(Value::Null) => None,
                Some(value) => Some(
                    value
                        .as_str()
                        .and_then(parse_uuid)
                        .ok_or_else(|| bad_json(&format!("{path}.id"), Kind::Uuid))?,
                ),
            };
            let mut values = Vec::with_capacity(self.fields.len());
            for field in self.fields {
                values.push(if field.from_body() {
                    field
                        .apply(field.read(item.get(field.name), &format!("{path}.{}", field.name))?)
                } else {
                    field.default_value()
                });
            }
            rows.push(ChildRecord { id, values });
        }
        Ok(rows)
    }

    /// The rules of the collection and of each row, into errors
    pub fn check(&self, rows: &[ChildRecord], errors: &mut Errors) {
        for rule in self.rules {
            match rule {
                Rule::Size(min, max) if rows.len() < *min || rows.len() > *max => {
                    errors.add(self.name, format!("tamanho deve ser entre {min} e {max}"));
                }
                Rule::NotEmpty if rows.is_empty() => errors.add(self.name, "não deve estar vazio"),
                _ => {}
            }
        }
        for (n, row) in rows.iter().enumerate() {
            for (field, value) in self.fields.iter().zip(&row.values) {
                validation::check(
                    errors,
                    &format!("{}[{n}].{}", self.name, field.name),
                    value,
                    field.rules,
                );
            }
        }
    }

    /// The rows of a replacing list (PUT /items): read, checked (422), all new
    pub fn replacing(&self, value: Option<&Value>) -> ApiResult<Vec<ChildRecord>> {
        if value.is_none_or(Value::is_null) {
            return Err(Problem::field(self.name, "não deve ser nulo").into());
        }
        let mut rows = self.read(value)?;
        let mut errors = Errors::new();
        self.check(&rows, &mut errors);
        errors.check()?;
        for row in rows.iter_mut() {
            row.id = None;
        }
        Ok(rows)
    }

    /// A new row with the defaults of the fields
    pub fn row(&self) -> ChildRecord {
        ChildRecord {
            id: None,
            values: self.fields.iter().map(Field::default_value).collect(),
        }
    }
}

impl ChildRecord {
    pub fn get<'a>(&'a self, child: &Child, name: &str) -> &'a Val {
        &self.values[child.index(name)]
    }

    pub fn set(&mut self, child: &Child, name: &str, value: Val) {
        self.values[child.index(name)] = value;
    }

    pub fn decimal(&self, child: &Child, name: &str) -> Decimal {
        self.get(child, name).as_decimal().unwrap_or_default()
    }
}

/// A record of a Spec: its id, its values in the order of the fields, and its children
#[derive(Clone, Debug)]
pub struct Record {
    pub spec: &'static super::resource::Spec,
    pub id: Option<Uuid>,
    pub values: Vec<Val>,
    pub children: Vec<Vec<ChildRecord>>,
    /// The JSON body it came from, for what the hooks read and the record does not keep
    /// (the paymentTermId of a title)
    pub body: Option<Map<String, Value>>,
}

impl PartialEq for Record {
    fn eq(&self, other: &Self) -> bool {
        self.id == other.id && self.values == other.values && self.children == other.children
    }
}

impl Record {
    pub fn empty(spec: &'static super::resource::Spec) -> Record {
        Record {
            spec,
            id: None,
            values: spec.fields.iter().map(Field::default_value).collect(),
            children: spec.children.iter().map(|_| vec![]).collect(),
            body: None,
        }
    }

    fn index(&self, name: &str) -> usize {
        self.spec
            .fields
            .iter()
            .position(|f| f.name == name)
            .unwrap_or_else(|| panic!("no field {name} in {}", self.spec.entity))
    }

    pub fn get(&self, name: &str) -> &Val {
        &self.values[self.index(name)]
    }

    pub fn set(&mut self, name: &str, value: Val) {
        let i = self.index(name);
        self.values[i] = value;
    }

    pub fn text(&self, name: &str) -> Option<&str> {
        self.get(name).as_text()
    }

    pub fn uuid(&self, name: &str) -> Option<Uuid> {
        self.get(name).as_uuid()
    }

    pub fn bool(&self, name: &str) -> bool {
        self.get(name).as_bool().unwrap_or(false)
    }

    pub fn id(&self) -> Uuid {
        self.id.expect("a stored record has an id")
    }

    /// The record of a request body: 400 for a value of another kind; the fields the API
    /// keeps (read only, hidden) take their defaults, and are copied from the stored record
    /// on an update
    pub fn from_body(spec: &'static super::resource::Spec, body: &Value) -> ApiResult<Record> {
        let object = body
            .as_object()
            .ok_or_else(|| Problem::bad_request("JSON inválido: o corpo deve ser um objeto."))?;
        let mut record = Record::empty(spec);
        record.body = Some(object.clone());
        record.id = match object.get("id") {
            None | Some(Value::Null) => None,
            Some(value) => Some(
                value
                    .as_str()
                    .and_then(parse_uuid)
                    .ok_or_else(|| bad_json("id", Kind::Uuid))?,
            ),
        };
        for (i, field) in spec.fields.iter().enumerate() {
            if field.from_body() {
                record.values[i] = field.apply(field.read(object.get(field.name), field.name)?);
            }
        }
        for (c, child) in spec.children.iter().enumerate() {
            record.children[c] = child.read(object.get(child.name))?;
        }
        Ok(record)
    }

    /// The record as the history keeps it (restore): every audited field
    pub fn from_snapshot(spec: &'static super::resource::Spec, data: &Value) -> ApiResult<Record> {
        let empty = Map::new();
        let object = data.as_object().unwrap_or(&empty);
        let mut record = Record::empty(spec);
        record.id = object
            .get("id")
            .and_then(Value::as_str)
            .and_then(parse_uuid);
        for (i, field) in spec.fields.iter().enumerate() {
            if let Some(value) = object.get(field.name).filter(|_| field.audited()) {
                record.values[i] = if value.is_null() {
                    Val::Null
                } else {
                    read_kind(field.kind, value).unwrap_or(Val::Null)
                };
            }
        }
        for (c, child) in spec.children.iter().enumerate() {
            for item in object
                .get(child.name)
                .and_then(Value::as_array)
                .into_iter()
                .flatten()
            {
                let id = item.get("id").and_then(Value::as_str).and_then(parse_uuid);
                let values = child
                    .fields
                    .iter()
                    .map(|field| match item.get(field.name) {
                        Some(value) if !value.is_null() => {
                            read_kind(field.kind, value).unwrap_or(Val::Null)
                        }
                        Some(_) => Val::Null,
                        None => field.default_value(),
                    })
                    .collect();
                record.children[c].push(ChildRecord { id, values });
            }
        }
        Ok(record)
    }

    /// The rules of the fields and of the children, into errors
    pub fn check(&self, errors: &mut Errors) {
        for (field, value) in self.spec.fields.iter().zip(&self.values) {
            if field.from_body() {
                validation::check(errors, field.name, value, field.rules);
            }
        }
        for (child, rows) in self.spec.children.iter().zip(&self.children) {
            child.check(rows, errors);
        }
    }

    /// The JSON of the API: id first, then the answered fields and the children
    pub fn view(&self) -> Map<String, Value> {
        self.json(|field| field.answered())
    }

    /// The JSON of the history: every audited field, the hidden ones too
    pub fn snapshot(&self) -> Value {
        Value::Object(self.json(|field| field.audited()))
    }

    fn json(&self, include: impl Fn(&Field) -> bool) -> Map<String, Value> {
        let mut map = Map::new();
        map.insert(
            "id".into(),
            self.id
                .map(|id| Value::String(id.to_string()))
                .unwrap_or(Value::Null),
        );
        for (field, value) in self.spec.fields.iter().zip(&self.values) {
            if include(field) {
                map.insert(field.name.into(), value.to_json(field.kind));
            }
        }
        for (child, rows) in self.spec.children.iter().zip(&self.children) {
            let items = rows
                .iter()
                .map(|row| {
                    let mut item = Map::new();
                    item.insert(
                        "id".into(),
                        row.id
                            .map(|id| Value::String(id.to_string()))
                            .unwrap_or(Value::Null),
                    );
                    for (field, value) in child.fields.iter().zip(&row.values) {
                        if include(field) {
                            item.insert(field.name.into(), value.to_json(field.kind));
                        }
                    }
                    Value::Object(item)
                })
                .collect();
            map.insert(child.name.into(), Value::Array(items));
        }
        map
    }
}

/// Binds a value of a kind (a typed null when it is null)
pub fn bind(query: &mut QueryBuilder<Postgres>, kind: Kind, value: &Val) {
    match (kind, value) {
        (Kind::Text, Val::Text(v)) => query.push_bind(v.clone()),
        (Kind::Text, _) => query.push_bind(None::<String>),
        (Kind::Uuid, Val::Uuid(v)) => query.push_bind(*v),
        (Kind::Uuid, _) => query.push_bind(None::<Uuid>),
        (Kind::Bool, Val::Bool(v)) => query.push_bind(*v),
        (Kind::Bool, _) => query.push_bind(None::<bool>),
        (Kind::SmallInt, Val::Int(v)) => query.push_bind(*v as i16),
        (Kind::SmallInt, _) => query.push_bind(None::<i16>),
        (Kind::Int, Val::Int(v)) => query.push_bind(*v as i32),
        (Kind::Int, _) => query.push_bind(None::<i32>),
        (Kind::BigInt, Val::Int(v)) => query.push_bind(*v),
        (Kind::BigInt, _) => query.push_bind(None::<i64>),
        (Kind::Decimal(_), Val::Decimal(v)) => query.push_bind(*v),
        (Kind::Decimal(_), _) => query.push_bind(None::<Decimal>),
        (Kind::Date, Val::Date(v)) => query.push_bind(*v),
        (Kind::Date, _) => query.push_bind(None::<NaiveDate>),
        (Kind::Instant, Val::Instant(v)) => query.push_bind(*v),
        (Kind::Instant, _) => query.push_bind(None::<DateTime<Utc>>),
        (Kind::TextList, Val::TextList(v)) => query.push_bind(v.clone()),
        (Kind::TextList, _) => query.push_bind(Vec::<String>::new()),
        (Kind::UuidList, Val::UuidList(v)) => query.push_bind(v.clone()),
        (Kind::UuidList, _) => query.push_bind(Vec::<Uuid>::new()),
        (Kind::Json, Val::Json(v)) => query.push_bind(sqlx::types::Json(v.clone())),
        (Kind::Json, _) => query.push_bind(None::<sqlx::types::Json<Value>>),
    };
}

/// Reads the column at index of a row as a value of the kind
pub fn decode(row: &PgRow, index: usize, kind: Kind) -> Result<Val, sqlx::Error> {
    Ok(match kind {
        Kind::Text => row
            .try_get::<Option<String>, _>(index)?
            .map(Val::Text)
            .unwrap_or(Val::Null),
        Kind::Uuid => row
            .try_get::<Option<Uuid>, _>(index)?
            .map(Val::Uuid)
            .unwrap_or(Val::Null),
        Kind::Bool => row
            .try_get::<Option<bool>, _>(index)?
            .map(Val::Bool)
            .unwrap_or(Val::Null),
        Kind::SmallInt => row
            .try_get::<Option<i16>, _>(index)?
            .map(|v| Val::Int(v as i64))
            .unwrap_or(Val::Null),
        Kind::Int => row
            .try_get::<Option<i32>, _>(index)?
            .map(|v| Val::Int(v as i64))
            .unwrap_or(Val::Null),
        Kind::BigInt => row
            .try_get::<Option<i64>, _>(index)?
            .map(Val::Int)
            .unwrap_or(Val::Null),
        Kind::Decimal(_) => row
            .try_get::<Option<Decimal>, _>(index)?
            .map(Val::Decimal)
            .unwrap_or(Val::Null),
        Kind::Date => row
            .try_get::<Option<NaiveDate>, _>(index)?
            .map(Val::Date)
            .unwrap_or(Val::Null),
        Kind::Instant => row
            .try_get::<Option<DateTime<Utc>>, _>(index)?
            .map(Val::Instant)
            .unwrap_or(Val::Null),
        Kind::TextList => Val::TextList(
            row.try_get::<Option<Vec<String>>, _>(index)?
                .unwrap_or_default(),
        ),
        Kind::UuidList => Val::UuidList(
            row.try_get::<Option<Vec<Uuid>>, _>(index)?
                .unwrap_or_default(),
        ),
        Kind::Json => row
            .try_get::<Option<sqlx::types::Json<Value>>, _>(index)?
            .map(|json| Val::Json(json.0))
            .unwrap_or(Val::Null),
    })
}
