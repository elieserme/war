use std::sync::Arc;

use sea_orm::DatabaseConnection;
use service::access::Accesses;
use service::auth::Auth;
use service::images::Images;
use service::jwt::Jwt;
use service::reports::Reports;

use crate::settings::Settings;

/// What every handler shares: the pool, the settings, the tokens, the access cache, the
/// auth flows, the images and the limits of the reports
#[derive(Clone)]
pub struct AppState {
    pub db: DatabaseConnection,
    pub settings: Arc<Settings>,
    pub jwt: Arc<Jwt>,
    pub accesses: Accesses,
    pub auth: Auth,
    pub images: Images,
    pub reports: Reports,
    pub lookups: service::lookups::Lookups,
    pub writes: service::tenant::WriteSlots,
}
