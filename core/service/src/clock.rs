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

/// The start of the day in São Paulo
pub fn start_of_day(day: NaiveDate) -> Instant {
    let offset = FixedOffset::west_opt(3 * 3600).expect("offset");
    day.and_hms_opt(0, 0, 0).expect("midnight").and_local_timezone(offset).single().expect("instant")
}
