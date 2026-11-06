//! The database of the API on SeaORM: one schema per company (t_<cnpj in lower case>) with
//! its tables, next to the global tables in public.
//!
//! Every access runs in a SeaORM transaction that already sees the tables of its company: its
//! search_path is set right after the BEGIN (set_config, local to the transaction) to the
//! schema of the company and public, or to public alone for the global tables, so the
//! entities name their tables without a schema. A transaction of a request is either a write
//! (`Tx`, core/audit.rs) or a read (`Db::read`), which is dropped without a commit at its end.

use std::ops::{Deref, DerefMut};
use std::sync::LazyLock;

use regex::Regex;
use std::fmt::Display;
use std::marker::PhantomData;

use sea_orm::sea_query::{Expr, Func, Query as SeaQuery, SimpleExpr};
use sea_orm::{
    ColIdx, ConnectionTrait, DatabaseConnection, DatabaseTransaction, DbBackend, DbErr, ExecResult,
    QueryResult, RuntimeErr, Statement, TransactionTrait, TryGetable, Value, Values,
};

/// The connection of the statements: a transaction of a company or of the global tables
pub type DbConn = DatabaseTransaction;

/// The pool of the API, as SeaORM connections
#[derive(Clone)]
pub struct Db {
    conn: DatabaseConnection,
}

/// A transaction of a company (or of the global tables), with its search_path set
pub struct Conn(DatabaseTransaction);

impl Deref for Conn {
    type Target = DatabaseTransaction;

    fn deref(&self) -> &DatabaseTransaction {
        &self.0
    }
}

impl DerefMut for Conn {
    fn deref_mut(&mut self) -> &mut DatabaseTransaction {
        &mut self.0
    }
}

impl Conn {
    pub async fn commit(self) -> Result<(), DbErr> {
        self.0.commit().await
    }
}

static CNPJ: LazyLock<Regex> = LazyLock::new(|| Regex::new("^[0-9A-Z]{12}[0-9]{2}$").unwrap());

/// The schema of a company: t_ and its CNPJ in lower case
pub fn schema_of(company: &str) -> Result<String, DbErr> {
    if !CNPJ.is_match(company) {
        return Err(DbErr::Custom(format!("not a company id: {company:?}")));
    }
    Ok(format!("t_{}", company.to_lowercase()))
}

/// The search_path of the tables of a company (its schema, then the global tables), or of
/// the global tables alone
fn search_path(company: &str) -> Result<String, DbErr> {
    if company.is_empty() {
        return Ok("public".into());
    }
    Ok(format!("{}, public", schema_of(company)?))
}

/// The first row of a select of one expression, with no table
pub async fn select_expr(
    conn: &impl ConnectionTrait,
    expr: SimpleExpr,
) -> Result<Option<QueryResult>, DbErr> {
    conn.query_one(&SeaQuery::select().expr(expr).to_owned())
        .await
}

/// Points the rest of the transaction at the tables of the company ("" for the global ones)
pub async fn use_company(conn: &impl ConnectionTrait, company: &str) -> Result<(), DbErr> {
    let path = search_path(company)?;
    select_expr(
        conn,
        Func::cust("set_config")
            .args([Expr::val("search_path"), Expr::val(path), Expr::val(true)])
            .into(),
    )
    .await?;
    Ok(())
}

/// Makes the schema of a company. Neither sea-query nor SeaORM builds a CREATE SCHEMA: this
/// is the one statement of the API not built by them, with the name checked by schema_of.
pub async fn create_schema(conn: &impl ConnectionTrait, company: &str) -> Result<(), DbErr> {
    let schema = schema_of(company)?;
    conn.execute_raw(Statement::from_string(
        DbBackend::Postgres,
        format!("create schema \"{schema}\""),
    ))
    .await?;
    Ok(())
}

impl Db {
    pub fn new(conn: DatabaseConnection) -> Db {
        Db { conn }
    }

    /// The SeaORM connection of the pool, for the migrations; every request goes through a
    /// transaction of read, global or begin
    pub fn connection(&self) -> &DatabaseConnection {
        &self.conn
    }

    /// A transaction that sees the tables of the company ("" for the global tables alone)
    pub async fn begin(&self, company: &str) -> Result<Conn, DbErr> {
        search_path(company)?;
        let tx = self.conn.begin().await?;
        use_company(&tx, company).await?;
        Ok(Conn(tx))
    }

    /// A read of the tables of the company: a transaction dropped without a commit
    pub async fn read(&self, company: &str) -> Result<Conn, DbErr> {
        self.begin(company).await
    }

    /// A transaction on the global tables: what it writes needs commit(); dropped, it rolls back
    pub async fn global(&self) -> Result<Conn, DbErr> {
        self.begin("").await
    }

    /// Whether the database answers
    pub async fn ping(&self) -> bool {
        self.conn.ping().await.is_ok()
    }
}

/// Whether the error is the wait for a connection running out
pub fn timed_out(error: &DbErr) -> bool {
    matches!(error, DbErr::ConnectionAcquire(_))
}

/// Whether the error is a constraint of the database: a unique key or a foreign key, as
/// SeaORM tells them, or a check or not-null constraint, as PostgreSQL words them
pub fn constraint(error: &DbErr) -> bool {
    if error.sql_err().is_some() {
        return true;
    }
    match error {
        DbErr::Exec(RuntimeErr::SqlxError(_)) | DbErr::Query(RuntimeErr::SqlxError(_)) => {
            let message = error.to_string();
            message.contains("violates check constraint")
                || message.contains("violates not-null constraint")
        }
        _ => false,
    }
}

/// A value as JSON (jsonb), for what is not a serde_json::Value already
pub fn json<T: serde::Serialize>(value: &T) -> Value {
    Value::Json(serde_json::to_value(value).ok().map(Box::new))
}

/// What a statement binds: the values SeaORM takes, by value or by reference, and their
/// options and lists
pub trait Bind {
    fn value(self) -> Value;
}

macro_rules! bind_types {
    ($($t:ty),*) => {$(
        impl Bind for $t {
            fn value(self) -> Value { self.into() }
        }
        impl Bind for &$t {
            fn value(self) -> Value { self.clone().into() }
        }
        impl Bind for Option<$t> {
            fn value(self) -> Value { self.into() }
        }
        impl Bind for &Option<$t> {
            fn value(self) -> Value { self.clone().into() }
        }
        impl Bind for Option<&$t> {
            fn value(self) -> Value { self.cloned().into() }
        }
    )*};
}

bind_types!(
    String,
    bool,
    i16,
    i32,
    i64,
    uuid::Uuid,
    rust_decimal::Decimal,
    chrono::NaiveDate,
    chrono::DateTime<chrono::Utc>,
    serde_json::Value
);

macro_rules! bind_lists {
    ($($t:ty),*) => {$(
        impl Bind for Vec<$t> {
            fn value(self) -> Value { self.into() }
        }
        impl Bind for &Vec<$t> {
            fn value(self) -> Value { self.clone().into() }
        }
        impl Bind for &[$t] {
            fn value(self) -> Value { self.to_vec().into() }
        }
    )*};
}

bind_lists!(String, uuid::Uuid);

impl Bind for &str {
    fn value(self) -> Value {
        self.to_string().into()
    }
}

impl Bind for &&str {
    fn value(self) -> Value {
        self.to_string().into()
    }
}

impl Bind for Option<&str> {
    fn value(self) -> Value {
        self.map(str::to_string).into()
    }
}

impl Bind for Vec<&str> {
    fn value(self) -> Value {
        self.into_iter()
            .map(str::to_string)
            .collect::<Vec<_>>()
            .into()
    }
}

impl Bind for &[&str] {
    fn value(self) -> Value {
        self.iter()
            .map(|s| s.to_string())
            .collect::<Vec<_>>()
            .into()
    }
}

impl Bind for Value {
    fn value(self) -> Value {
        self
    }
}

/// A sea-query statement (select, insert, update, delete) as a statement to run
pub fn stmt(statement: &impl sea_orm::StatementBuilder) -> Query {
    let built = DbBackend::Postgres.build(statement);
    Query {
        sql: built.sql,
        values: built.values.map(|v| v.0).unwrap_or_default(),
    }
}

/// A column of a sea-query statement, by name (or table.name)
pub fn col(name: &str) -> sea_orm::sea_query::Expr {
    match name.split_once('.') {
        Some((table, column)) => sea_orm::sea_query::Expr::col((
            sea_orm::sea_query::Alias::new(table),
            sea_orm::sea_query::Alias::new(column),
        )),
        None => sea_orm::sea_query::Expr::col(sea_orm::sea_query::Alias::new(name)),
    }
}

/// The conditions of a where (all of them), added in pieces: sea-query expressions, or SQL
/// written in the code with its values as $1, $2, ... (numbered again in the statement)
#[derive(Clone)]
pub struct Conditions(sea_orm::sea_query::Condition);

impl Default for Conditions {
    fn default() -> Self {
        Conditions(sea_orm::sea_query::Condition::all())
    }
}

impl Conditions {
    pub fn new() -> Conditions {
        Conditions::default()
    }

    pub fn and(&mut self, condition: impl sea_orm::sea_query::IntoCondition) -> &mut Self {
        let all = std::mem::replace(&mut self.0, sea_orm::sea_query::Condition::all());
        self.0 = all.add(condition);
        self
    }

    /// SQL of the code (never of the request) with its values as $1, $2, ...
    pub fn sql(
        &mut self,
        sql: impl Into<String>,
        values: impl IntoIterator<Item = Value>,
    ) -> &mut Self {
        self.and(sea_orm::sea_query::Expr::cust_with_values(
            sql.into(),
            values,
        ))
    }

    pub fn condition(&self) -> sea_orm::sea_query::Condition {
        self.0.clone()
    }
}

/// A table of a sea-query statement, by name
pub fn table(name: &str) -> sea_orm::sea_query::Alias {
    sea_orm::sea_query::Alias::new(name)
}

fn statement(sql: String, values: Vec<Value>) -> Statement {
    Statement::from_sql_and_values(DbBackend::Postgres, sql, Values(values))
}

/// A row of a result, read by index (0, 1, ...) or by column name
pub struct Row(QueryResult);

impl Row {
    pub fn try_get<T: TryGetable, I: ColIdx>(&self, index: I) -> Result<T, DbErr> {
        self.0.try_get_by(index)
    }

    /// The value, for a column whose type the SQL fixes; a wrong type is a bug
    pub fn get<T: TryGetable, I: ColIdx>(&self, index: I) -> T {
        self.try_get(index)
            .unwrap_or_else(|e| panic!("column {index:?}: {e}"))
    }

    pub fn len(&self) -> usize {
        self.0.column_names().len()
    }

    pub fn is_empty(&self) -> bool {
        self.len() == 0
    }

    pub fn result(&self) -> &QueryResult {
        &self.0
    }
}

/// What a row is read as: a tuple of values, or a struct that derives FromQueryResult
/// (listed with from_row!)
pub trait FromRow: Sized {
    fn from_row(row: &Row) -> Result<Self, DbErr>;
}

macro_rules! tuple_rows {
    ($(($($t:ident $i:tt),+)),+) => {$(
        impl<$($t: TryGetable),+> FromRow for ($($t,)+) {
            fn from_row(row: &Row) -> Result<Self, DbErr> {
                Ok(($(row.try_get::<$t, usize>($i)?,)+))
            }
        }
    )+};
}

tuple_rows!(
    (A 0),
    (A 0, B 1),
    (A 0, B 1, C 2),
    (A 0, B 1, C 2, D 3),
    (A 0, B 1, C 2, D 3, E 4),
    (A 0, B 1, C 2, D 3, E 4, F 5),
    (A 0, B 1, C 2, D 3, E 4, F 5, G 6),
    (A 0, B 1, C 2, D 3, E 4, F 5, G 6, H 7),
    (A 0, B 1, C 2, D 3, E 4, F 5, G 6, H 7, I 8),
    (A 0, B 1, C 2, D 3, E 4, F 5, G 6, H 7, I 8, J 9),
    (A 0, B 1, C 2, D 3, E 4, F 5, G 6, H 7, I 8, J 9, K 10),
    (A 0, B 1, C 2, D 3, E 4, F 5, G 6, H 7, I 8, J 9, K 10, L 11)
);

/// FromRow for structs that derive sea_orm::FromQueryResult (columns by name)
#[macro_export]
macro_rules! from_row {
    ($($t:ty),+ $(,)?) => {$(
        impl $crate::core::db::FromRow for $t {
            fn from_row(row: &$crate::core::db::Row) -> Result<Self, sea_orm::DbErr> {
                <$t as sea_orm::FromQueryResult>::from_query_result(row.result(), "")
            }
        }
    )+};
}

/// The SQL of a statement and its values
pub struct Query {
    sql: String,
    values: Vec<Value>,
}

/// A statement with $1, $2, ... and its values, bound in order
pub fn query(sql: impl Into<String>) -> Query {
    Query {
        sql: sql.into(),
        values: Vec::new(),
    }
}

impl Query {
    pub fn bind(mut self, value: impl Bind) -> Self {
        self.values.push(value.value());
        self
    }

    fn statement(self) -> Statement {
        statement(self.sql, self.values)
    }

    pub async fn execute(self, conn: &DatabaseTransaction) -> Result<ExecResult, DbErr> {
        conn.execute_raw(self.statement()).await
    }

    pub async fn fetch_one(self, conn: &DatabaseTransaction) -> Result<Row, DbErr> {
        conn.query_one_raw(self.statement())
            .await?
            .map(Row)
            .ok_or_else(|| DbErr::RecordNotFound("no rows returned".into()))
    }

    pub async fn fetch_optional(self, conn: &DatabaseTransaction) -> Result<Option<Row>, DbErr> {
        Ok(conn.query_one_raw(self.statement()).await?.map(Row))
    }

    pub async fn fetch_all(self, conn: &DatabaseTransaction) -> Result<Vec<Row>, DbErr> {
        Ok(conn
            .query_all_raw(self.statement())
            .await?
            .into_iter()
            .map(Row)
            .collect())
    }
}

fn decode<T: FromRow>(row: &Row) -> Result<T, DbErr> {
    T::from_row(row)
}

fn scalar<T: TryGetable>(row: &Row) -> Result<T, DbErr> {
    row.try_get(0usize)
}

/// A statement whose rows are read as T (FromRow: a tuple or a struct)
pub struct QueryAs<T> {
    query: Query,
    row: PhantomData<fn() -> T>,
}

pub fn query_as<T>(sql: impl Into<String>) -> QueryAs<T> {
    QueryAs {
        query: query(sql),
        row: PhantomData,
    }
}

impl<T: FromRow> QueryAs<T> {
    pub fn bind(mut self, value: impl Bind) -> Self {
        self.query = self.query.bind(value);
        self
    }

    pub async fn fetch_one(self, conn: &DatabaseTransaction) -> Result<T, DbErr> {
        decode(&self.query.fetch_one(conn).await?)
    }

    pub async fn fetch_optional(self, conn: &DatabaseTransaction) -> Result<Option<T>, DbErr> {
        self.query
            .fetch_optional(conn)
            .await?
            .map(|row| decode(&row))
            .transpose()
    }

    pub async fn fetch_all(self, conn: &DatabaseTransaction) -> Result<Vec<T>, DbErr> {
        self.query
            .fetch_all(conn)
            .await?
            .iter()
            .map(decode)
            .collect()
    }
}

/// A statement whose first column is read as T
pub struct QueryScalar<T> {
    query: Query,
    value: PhantomData<fn() -> T>,
}

pub fn query_scalar<T>(sql: impl Into<String>) -> QueryScalar<T> {
    QueryScalar {
        query: query(sql),
        value: PhantomData,
    }
}

impl<T: TryGetable> QueryScalar<T> {
    pub fn bind(mut self, value: impl Bind) -> Self {
        self.query = self.query.bind(value);
        self
    }

    pub async fn fetch_one(self, conn: &DatabaseTransaction) -> Result<T, DbErr> {
        scalar(&self.query.fetch_one(conn).await?)
    }

    pub async fn fetch_optional(self, conn: &DatabaseTransaction) -> Result<Option<T>, DbErr> {
        self.query
            .fetch_optional(conn)
            .await?
            .map(|row| scalar(&row))
            .transpose()
    }

    pub async fn fetch_all(self, conn: &DatabaseTransaction) -> Result<Vec<T>, DbErr> {
        self.query
            .fetch_all(conn)
            .await?
            .iter()
            .map(scalar)
            .collect()
    }
}

/// SQL built in pieces, each value bound at its place as $n (the QueryBuilder of sqlx)
pub struct Builder {
    sql: String,
    values: Vec<Value>,
}

impl Builder {
    pub fn new(sql: impl Into<String>) -> Builder {
        Builder {
            sql: sql.into(),
            values: Vec::new(),
        }
    }

    pub fn push(&mut self, sql: impl Display) -> &mut Self {
        use std::fmt::Write;
        let _ = write!(self.sql, "{sql}");
        self
    }

    pub fn push_bind(&mut self, value: impl Bind) -> &mut Self {
        self.values.push(value.value());
        let n = self.values.len();
        self.push(format_args!("${n}"))
    }

    /// Pieces with sep between them
    pub fn separated(&mut self, sep: &'static str) -> Separated<'_> {
        Separated {
            builder: self,
            sep,
            first: true,
        }
    }

    pub fn sql(&self) -> &str {
        &self.sql
    }

    fn take(&mut self) -> Query {
        Query {
            sql: std::mem::take(&mut self.sql),
            values: std::mem::take(&mut self.values),
        }
    }

    pub fn build(&mut self) -> Query {
        self.take()
    }

    pub fn build_query_as<T>(&mut self) -> QueryAs<T> {
        QueryAs {
            query: self.take(),
            row: PhantomData,
        }
    }

    pub fn build_query_scalar<T>(&mut self) -> QueryScalar<T> {
        QueryScalar {
            query: self.take(),
            value: PhantomData,
        }
    }
}

pub struct Separated<'b> {
    builder: &'b mut Builder,
    sep: &'static str,
    first: bool,
}

impl Separated<'_> {
    fn next(&mut self) {
        if !self.first {
            self.builder.push(self.sep);
        }
        self.first = false;
    }

    pub fn push(&mut self, sql: impl Display) -> &mut Self {
        self.next();
        self.builder.push(sql);
        self
    }

    pub fn push_bind(&mut self, value: impl Bind) -> &mut Self {
        self.next();
        self.builder.push_bind(value);
        self
    }

    pub fn push_unseparated(&mut self, sql: impl Display) -> &mut Self {
        self.builder.push(sql);
        self
    }

    pub fn push_bind_unseparated(&mut self, value: impl Bind) -> &mut Self {
        self.builder.push_bind(value);
        self
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn schemas_of_companies() {
        assert_eq!(schema_of("12ABC34500018").ok(), None);
        assert_eq!(schema_of("12ABC345000188").unwrap(), "t_12abc345000188");
        assert!(schema_of("12abc345000188").is_err());
        assert!(schema_of("12ABC3450001\"; drop").is_err());
        assert_eq!(search_path("").unwrap(), "public");
        assert_eq!(
            search_path("11222333000181").unwrap(),
            "t_11222333000181, public"
        );
    }

    #[test]
    fn the_builder_numbers_the_values() {
        let mut b = Builder::new("select 1 where a = ");
        b.push_bind(1i64).push(" and b in (");
        let mut list = b.separated(", ");
        list.push_bind("x").push_bind("y");
        b.push(")");
        assert_eq!(b.sql(), "select 1 where a = $1 and b in ($2, $3)");
    }
}

/// What the statements built with sea-query use: `use crate::core::db::sql::*;`
/// Whether the select finds a row: reads only a constant of the first one
pub async fn exists<E: sea_orm::EntityTrait>(
    select: sea_orm::Select<E>,
    conn: &impl ConnectionTrait,
) -> Result<bool, DbErr> {
    use sea_orm::QuerySelect;
    let found: Option<i32> = select
        .select_only()
        .expr(sea_orm::sea_query::Expr::val(1))
        .limit(1)
        .into_tuple()
        .one(conn)
        .await?;
    Ok(found.is_some())
}

/// What the modules use to build SQL: sea-query and the traits of the entities
pub mod sql {
    pub use super::{Conditions, col, exists, table};
    pub use sea_orm::sea_query::{
        Alias, Condition, Expr, ExprTrait, JoinType, LockType, Order, Query, SelectStatement,
    };
    pub use sea_orm::{
        ActiveValue::Set, ColumnTrait, EntityTrait, PaginatorTrait, QueryFilter, QueryOrder,
        QuerySelect, RelationTrait,
    };
}
