//! The time of the API: instants in UTC (to the microsecond, as PostgreSQL keeps them) and
//! the day as it is in São Paulo (UTC-3, no daylight saving time since 2019)

use chrono::{DateTime, FixedOffset, NaiveDate, SubsecRound, Utc};

pub type Instant = DateTime<FixedOffset>;

pub fn now() -> Instant {
    Utc::now().trunc_subsecs(6).fixed_offset()
}

pub fn today() -> NaiveDate {
    (Utc::now() + chrono::Duration::hours(-3)).date_naive()
}
