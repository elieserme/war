//! The tests of the API over HTTP, ported from the tests of the former .NET API: one binary,
//! so they share one PostgreSQL.

#[path = "../support/mod.rs"]
mod support;

mod auth;
mod catalog;
mod demo;
mod docs;
mod entities;
mod finance;
mod mail;
mod membership;
mod partners;
mod pgbouncer;
mod problem;
mod products;
mod purchases;
mod registers;
mod reports;
mod sales;
mod service_orders;
mod stock;
mod tenancy;
mod util;
