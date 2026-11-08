//! The business rules of the API, on the entities of `entity` (SeaORM's service layer).
//! The HTTP layer (`api`) only reads requests, checks permissions and calls these.

pub mod tenant;

pub use sea_orm;
