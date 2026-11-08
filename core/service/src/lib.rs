//! The business rules of the API, on the entities of `entity` (SeaORM's service layer).
//! The HTTP layer (`api`) reads the requests, checks the permissions and calls these.

pub mod access;
pub mod audit;
pub mod auth;
pub mod catalog;
pub mod clock;
pub mod documents;
pub mod error;
pub mod json;
pub mod jwt;
pub mod mail;
pub mod memberships;
pub mod security;
pub mod seeder;
pub mod tenant;

pub use sea_orm;
