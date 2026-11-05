//! The database of the API on SeaORM: one schema per company (t_<cnpj in lower case>) with
//! its tables, next to the global tables in public, as the Go API keeps them.
//!
//! Every access runs in a SeaORM transaction that already sees the tables of its company:
//! `set local search_path to "t_x", public` right after the BEGIN (or `public` alone for the
//! global tables), so the SQL names its tables without a schema and without a tenant_id. A
//! transaction of a request is either a write (`Tx`, core/audit.rs) or a read (`Db::read`),
//! which is dropped without a commit at its end.
//!
//! The statements go through `query`, `query_as`, `query_scalar` and `Builder`, shaped like
//! the ones of sqlx: the SQL with $1, $2, ... and its values as SeaORM values, run with
//! `Statement` on the transaction. A row is the PgRow under the SeaORM result.

use std::fmt::Display;
use std::marker::PhantomData;
use std::ops::{Deref, DerefMut};
use std::sync::LazyLock;

use regex::Regex;
use sea_orm::{
    ConnectionTrait, DatabaseConnection, DatabaseTransaction, DbBackend, DbErr, ExecResult,
    QueryResult, RuntimeErr, Statement, TransactionTrait, Value, Values,
};
use sqlx::postgres::PgRow;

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
/// the global tables alone; the schema is checked by schema_of, so it is safe in the SQL
pub fn search_path(company: &str) -> Result<String, DbErr> {
    if company.is_empty() {
        return Ok("public".into());
    }
    Ok(format!("\"{}\", public", schema_of(company)?))
}

impl Db {
    pub fn new(pool: sqlx::PgPool) -> Db {
        Db {
            conn: DatabaseConnection::from(pool),
        }
    }

    /// The SeaORM connection of the pool, for the migrations; every request goes through a
    /// transaction of read, global or begin
    pub fn connection(&self) -> &DatabaseConnection {
        &self.conn
    }

    pub fn pool(&self) -> &sqlx::PgPool {
        self.conn.get_postgres_connection_pool()
    }

    /// A transaction that sees the tables of the company ("" for the global tables alone)
    pub async fn begin(&self, company: &str) -> Result<Conn, DbErr> {
        let path = search_path(company)?;
        let tx = self.conn.begin().await?;
        tx.execute_unprepared(&format!("set local search_path to {path}"))
            .await?;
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
        || matches!(sqlx_error(error), Some(sqlx::Error::PoolTimedOut))
}

/// The SQLSTATE of a database error
pub fn sql_state(error: &DbErr) -> Option<String> {
    match sqlx_error(error)? {
        sqlx::Error::Database(db) => db.code().map(|code| code.to_string()),
        _ => None,
    }
}

fn sqlx_error(error: &DbErr) -> Option<&sqlx::Error> {
    match error {
        DbErr::Conn(RuntimeErr::SqlxError(e))
        | DbErr::Exec(RuntimeErr::SqlxError(e))
        | DbErr::Query(RuntimeErr::SqlxError(e)) => Some(&**e),
        _ => None,
    }
}

/// A value as JSON (jsonb), for what is not a serde_json::Value already
pub fn json<T: serde::Serialize>(value: &T) -> Value {
    Value::Json(serde_json::to_value(value).ok().map(Box::new))
}

/// A database error of a row read with sqlx (try_get), as a DbErr
pub fn row_err(error: sqlx::Error) -> DbErr {
    DbErr::Type(error.to_string())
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
        self.into_iter().map(str::to_string).collect::<Vec<_>>().into()
    }
}

impl Bind for &[&str] {
    fn value(self) -> Value {
        self.iter().map(|s| s.to_string()).collect::<Vec<_>>().into()
    }
}

impl Bind for Value {
    fn value(self) -> Value {
        self
    }
}

fn statement(sql: String, values: Vec<Value>) -> Statement {
    Statement::from_sql_and_values(DbBackend::Postgres, sql, Values(values))
}

/// A row: the PgRow of the result, read with sqlx::Row (try_get, get)
pub struct Row(QueryResult);

impl Deref for Row {
    type Target = PgRow;

    fn deref(&self) -> &PgRow {
        self.0
            .try_as_pg_row()
            .expect("a PostgreSQL row")
    }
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

fn decode<T: for<'r> sqlx::FromRow<'r, PgRow>>(row: &Row) -> Result<T, DbErr> {
    T::from_row(row).map_err(|e| DbErr::Type(e.to_string()))
}

fn scalar<T>(row: &Row) -> Result<T, DbErr>
where
    T: for<'r> sqlx::Decode<'r, sqlx::Postgres> + sqlx::Type<sqlx::Postgres>,
{
    sqlx::Row::try_get(&**row, 0).map_err(|e| DbErr::Type(e.to_string()))
}

/// A statement whose rows are read as T (sqlx::FromRow, a struct or a tuple)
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

impl<T: for<'r> sqlx::FromRow<'r, PgRow>> QueryAs<T> {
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

impl<T> QueryScalar<T>
where
    T: for<'r> sqlx::Decode<'r, sqlx::Postgres> + sqlx::Type<sqlx::Postgres>,
{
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
            "\"t_11222333000181\", public"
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
