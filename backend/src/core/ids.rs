use std::sync::Mutex;

use chrono::{DateTime, SubsecRound, Utc};
use uuid::Uuid;

static LAST: Mutex<u128> = Mutex::new(0);

/// A UUID v7, monotonic in the process, as children are ordered by id (the @OrderBy("id")
/// of the Java API): within a millisecond the random bits could go back, so the next one is
/// the last plus one
pub fn new_id() -> Uuid {
    let mut last = LAST.lock().unwrap_or_else(|e| e.into_inner());
    let mut id = Uuid::now_v7().as_u128();
    if id <= *last {
        // The low 62 bits are random; the variant and the version above them stay
        id = *last + 1;
    }
    *last = id;
    Uuid::from_u128(id)
}

/// RFC 9562 version 7 and variant 10, as the Java API requires of the ids it is given
pub fn is_v7(id: &Uuid) -> bool {
    id.get_version_num() == 7 && matches!(id.get_variant(), uuid::Variant::RFC4122)
}

/// The version digit as the message of the Java API names it ("got version 4")
pub fn version_digit(id: &Uuid) -> char {
    id.hyphenated().to_string().chars().nth(14).unwrap_or('0')
}

pub fn not_v7_message(id: &Uuid) -> String {
    format!(
        "Invalid UUID version: expected version 7, got version {}",
        version_digit(id)
    )
}

/// Now, in microseconds as the database keeps it, so a value answered before and after a
/// read is the same
pub fn now() -> DateTime<Utc> {
    Utc::now().trunc_subsecs(6)
}

/// Today in São Paulo (UTC-3, without daylight saving since 2019)
pub fn today() -> chrono::NaiveDate {
    (Utc::now() - chrono::Duration::hours(3)).date_naive()
}

/// The start of a day of the company (01 §5): São Paulo until the company has a timezone
pub fn start_of_day(date: chrono::NaiveDate) -> DateTime<Utc> {
    date.and_time(chrono::NaiveTime::MIN).and_utc() + chrono::Duration::hours(3)
}

/// An instant as the clock of the company shows it (São Paulo, as start_of_day)
pub fn local(at: DateTime<Utc>) -> chrono::NaiveDateTime {
    (at - chrono::Duration::hours(3)).naive_utc()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn ids_are_v7_and_increase() {
        let mut previous = new_id();
        assert!(is_v7(&previous));
        for _ in 0..10_000 {
            let id = new_id();
            assert!(id > previous);
            assert!(is_v7(&id));
            previous = id;
        }
        assert!(!is_v7(&Uuid::new_v4()));
        assert_eq!(version_digit(&Uuid::new_v4()), '4');
    }
}
