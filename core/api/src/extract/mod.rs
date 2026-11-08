pub mod caller;

pub use caller::{Caller, MaybeCaller};

use uuid::Uuid;

use crate::error::Problem;

/// An id of the path: a UUID, else 400 (`/colors/abc`)
pub fn path_id(text: &str) -> Result<Uuid, Problem> {
    Uuid::parse_str(text).map_err(|_| Problem::bad_request(format!("Parâmetro inválido no caminho: '{text}' não é um UUID.")))
}
