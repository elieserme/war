//! The database of the API on SeaORM: one schema per company (t_<cnpj in lower case>) with
//! its tables, next to the global tables in public.
//!
//! Each company has its own SeaORM pool, whose connections see its schema and public: the
//! pool sets their search_path once, when it opens them (`ConnectOptions::
//! set_schema_search_path`), so the entities name their tables without a schema and no
//! statement sets it again. The global tables have the pool of public. A read (`Db::read`)
//! runs its statements on the pool, each on its own, without BEGIN and ROLLBACK; a write
//! (`Db::begin`, `Tx` of core/audit.rs) is a transaction on the pool. The pools of the
//! companies are kept while they are in use and closed after some time unused.

use std::ops::Deref;
use std::sync::LazyLock;
use std::time::Duration;

use moka::future::Cache;
use regex::Regex;

use sea_orm::sea_query::{Expr, Func, Query as SeaQuery, SimpleExpr};
use sea_orm::{
    ConnectOptions, ConnectionTrait, Database, DatabaseConnection, DatabaseTransaction, DbBackend,
    DbErr, ExecResult, QueryResult, RuntimeErr, Statement, TransactionTrait,
};

/// The connection of the statements: the pool of a company (a read) or a transaction on it
pub enum DbConn {
    Pool(DatabaseConnection),
    Tx(DatabaseTransaction),
}

#[async_trait::async_trait]
impl ConnectionTrait for DbConn {
    fn get_database_backend(&self) -> DbBackend {
        match self {
            DbConn::Pool(c) => c.get_database_backend(),
            DbConn::Tx(c) => c.get_database_backend(),
        }
    }

    async fn execute_raw(&self, stmt: Statement) -> Result<ExecResult, DbErr> {
        match self {
            DbConn::Pool(c) => c.execute_raw(stmt).await,
            DbConn::Tx(c) => c.execute_raw(stmt).await,
        }
    }

    async fn execute_unprepared(&self, sql: &str) -> Result<ExecResult, DbErr> {
        match self {
            DbConn::Pool(c) => c.execute_unprepared(sql).await,
            DbConn::Tx(c) => c.execute_unprepared(sql).await,
        }
    }

    async fn query_one_raw(&self, stmt: Statement) -> Result<Option<QueryResult>, DbErr> {
        match self {
            DbConn::Pool(c) => c.query_one_raw(stmt).await,
            DbConn::Tx(c) => c.query_one_raw(stmt).await,
        }
    }

    async fn query_all_raw(&self, stmt: Statement) -> Result<Vec<QueryResult>, DbErr> {
        match self {
            DbConn::Pool(c) => c.query_all_raw(stmt).await,
            DbConn::Tx(c) => c.query_all_raw(stmt).await,
        }
    }
}

/// What sea-orm-migration and the APIs that take any connection run on
impl<'c> sea_orm::IntoDatabaseExecutor<'c> for &'c DbConn {
    fn into_database_executor(self) -> sea_orm::DatabaseExecutor<'c> {
        match self {
            DbConn::Pool(c) => c.into(),
            DbConn::Tx(c) => c.into(),
        }
    }
}

/// The pools of the API: public's and, by company, the ones of their schemas
#[derive(Clone)]
pub struct Db {
    conn: DatabaseConnection,
    options: ConnectOptions,
    companies: Cache<String, DatabaseConnection>,
}

/// A read or a transaction of a company (or of the global tables)
pub struct Conn(DbConn);

impl Deref for Conn {
    type Target = DbConn;

    fn deref(&self) -> &DbConn {
        &self.0
    }
}

impl Conn {
    /// Commits a transaction; a read has nothing to commit
    pub async fn commit(self) -> Result<(), DbErr> {
        match self.0 {
            DbConn::Tx(tx) => tx.commit().await,
            DbConn::Pool(_) => Ok(()),
        }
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
    Ok(format!("{},public", schema_of(company)?))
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

/// How long the pool of a company is kept unused, and how long its connections stay idle
const COMPANY_POOL_IDLE: Duration = Duration::from_secs(600);
const COMPANY_CONNECTION_IDLE: Duration = Duration::from_secs(60);

impl Db {
    /// The pool of public with these options, and the ones of the companies made from them
    /// when first used (at most `company_pools` kept at once)
    pub async fn connect(options: ConnectOptions, company_pools: u64) -> Result<Db, DbErr> {
        let mut global = options.clone();
        global.set_schema_search_path("public");
        Ok(Db {
            conn: Database::connect(global).await?,
            options,
            companies: Cache::builder()
                .max_capacity(company_pools)
                .time_to_idle(COMPANY_POOL_IDLE)
                .build(),
        })
    }

    /// The SeaORM connection of public's pool, for the migrations; every request goes
    /// through read, global or begin
    pub fn connection(&self) -> &DatabaseConnection {
        &self.conn
    }

    /// The pool of the company ("" for public's): its connections see its schema
    async fn pool(&self, company: &str) -> Result<DatabaseConnection, DbErr> {
        if company.is_empty() {
            return Ok(self.conn.clone());
        }
        let path = search_path(company)?;
        let options = self.options.clone();
        self.companies
            .try_get_with(company.to_string(), async move {
                let mut options = options;
                options
                    .set_schema_search_path(path)
                    .min_connections(0)
                    .idle_timeout(COMPANY_CONNECTION_IDLE)
                    .connect_lazy(true);
                Database::connect(options).await
            })
            .await
            .map_err(|e| (*e).clone())
    }

    /// A transaction that sees the tables of the company ("" for the global tables alone)
    pub async fn begin(&self, company: &str) -> Result<Conn, DbErr> {
        Ok(Conn(DbConn::Tx(self.pool(company).await?.begin().await?)))
    }

    /// A read of the tables of the company: its statements on the pool, each on its own
    pub async fn read(&self, company: &str) -> Result<Conn, DbErr> {
        Ok(Conn(DbConn::Pool(self.pool(company).await?)))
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

/// The conditions of a where (all of them), added in pieces as sea-query expressions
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

    pub fn condition(&self) -> sea_orm::sea_query::Condition {
        self.0.clone()
    }
}

/// A table of a sea-query statement, by name
pub fn table(name: &str) -> sea_orm::sea_query::Alias {
    sea_orm::sea_query::Alias::new(name)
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
            "t_11222333000181,public"
        );
    }
}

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
    pub use super::{Conditions, Total, col, exists, table};
    pub use sea_orm::sea_query::{
        Alias, Condition, Expr, ExprTrait, JoinType, LockType, Order, Query, SelectStatement,
    };
    pub use sea_orm::{
        ActiveValue::Set, ColumnTrait, EntityTrait, PaginatorTrait, QueryFilter, QueryOrder,
        QuerySelect, RelationTrait,
    };
}

/// The count of the rows of a select as a plain count(*) over its from, joins and where:
/// SeaORM's PaginatorTrait::count wraps the select of every column in a subquery instead
#[async_trait::async_trait]
pub trait Total {
    async fn total<C: ConnectionTrait>(self, conn: &C) -> Result<u64, DbErr>;
}

#[async_trait::async_trait]
impl<E: sea_orm::EntityTrait> Total for sea_orm::Select<E> {
    async fn total<C: ConnectionTrait>(self, conn: &C) -> Result<u64, DbErr> {
        use sea_orm::sea_query::ExprTrait;
        use sea_orm::{QuerySelect, QueryTrait};
        let mut select = self
            .select_only()
            .expr(Expr::col(sea_orm::sea_query::Asterisk).count());
        QueryTrait::query(&mut select).clear_order_by();
        let count: Option<i64> = select.into_tuple().one(conn).await?;
        Ok(count.unwrap_or(0) as u64)
    }
}
