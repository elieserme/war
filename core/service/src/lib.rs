//! The business rules of the API, on the entities of `entity` (SeaORM's service layer).
//! The HTTP layer (`api`) reads the requests, checks the permissions and calls these.

pub mod access;
pub mod audit;
pub mod auth;
pub mod cash;
pub mod catalog;
pub mod charges;
pub mod categories;
pub mod clock;
pub mod documents;
pub mod enums;
pub mod crud;
pub mod dashboard;
pub mod error;
pub mod images;
pub mod filters;
pub mod finance;
pub mod invitations;
pub mod jobs;
pub mod lookups;
pub mod json;
pub mod jwt;
pub mod ledger;
pub mod mail;
pub mod partners;
pub mod payments;
pub mod products;
pub mod purchases;
pub mod memberships;
pub mod registers;
pub mod reports;
pub mod roles;
pub mod sales;
pub mod rules;
pub mod security;
pub mod service_orders;
pub mod stock;
pub mod stock_documents;
pub mod seeder;
pub mod tenant;

pub use sea_orm;
