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

use sea_orm::sea_query::{Expr, Func, Query as SeaQuery, SimpleExpr};
use sea_orm::{
    ConnectionTrait, DatabaseConnection, DatabaseTransaction, DbBackend, DbErr, QueryResult,
    RuntimeErr, Statement, TransactionTrait,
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
            "t_11222333000181, public"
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
    pub use super::{Conditions, col, exists, table};
    pub use sea_orm::sea_query::{
        Alias, Condition, Expr, ExprTrait, JoinType, LockType, Order, Query, SelectStatement,
    };
    pub use sea_orm::{
        ActiveValue::Set, ColumnTrait, EntityTrait, PaginatorTrait, QueryFilter, QueryOrder,
        QuerySelect, RelationTrait,
    };
}
