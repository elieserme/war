use std::ops::Deref;
use std::sync::Arc;

use crate::core::access::Accesses;
use crate::core::audit::WriteSlots;
use crate::core::db::Db;
use crate::core::images::Images;
use crate::core::mail::Mailer;
use crate::core::security::Jwt;
use crate::core::settings::Settings;
use crate::util::lookups::Lookups;

/// The services of the API, shared by every request
pub struct Services {
    pub db: Db,
    pub settings: Settings,
    pub jwt: Jwt,
    pub accesses: Accesses,
    pub images: Images,
    pub mailer: Arc<dyn Mailer>,
    pub lookups: Lookups,
    pub write_slots: WriteSlots,
}

#[derive(Clone)]
pub struct AppState(pub Arc<Services>);

impl Deref for AppState {
    type Target = Services;

    fn deref(&self) -> &Services {
        &self.0
    }
}
