pub mod caller;
pub mod origin;
pub mod upload;

pub use caller::{Caller, MaybeCaller};
pub use origin::Origin;
pub use upload::Upload;

use uuid::Uuid;

use crate::error::Problem;

/// An id of the path: a UUID, else 400 (`/colors/abc`)
pub fn path_id(text: &str) -> Result<Uuid, Problem> {
    Uuid::parse_str(text).map_err(|_| Problem::bad_request("Parâmetro inválido no caminho."))
}
