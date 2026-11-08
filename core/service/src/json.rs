//! The JSON conventions of the contract (docs/02-api.md §7.1, 01 §5) that serde does not
//! write by default

/// An instant as Java's `Instant.toString` writes it: UTC with `Z`, the fraction in groups
/// of 3 digits and none when zero (`2026-10-25T02:28:28.486282Z`)
pub mod instant {
    use chrono::{DateTime, TimeZone, Timelike, Utc};
    use serde::Serializer;

    pub fn text<Tz: TimeZone>(value: &DateTime<Tz>) -> String {
        let t = value.with_timezone(&Utc);
        let base = t.format("%Y-%m-%dT%H:%M:%S");
        let nanos = t.nanosecond() % 1_000_000_000;
        if nanos == 0 {
            return format!("{base}Z");
        }
        let mut fraction = format!("{nanos:09}");
        if fraction.ends_with("000000") {
            fraction.truncate(3);
        } else if fraction.ends_with("000") {
            fraction.truncate(6);
        }
        format!("{base}.{fraction}Z")
    }

    pub fn serialize<S: Serializer, Tz: TimeZone>(value: &DateTime<Tz>, s: S) -> Result<S::Ok, S::Error> {
        s.serialize_str(&text(value))
    }

    pub mod option {
        use chrono::{DateTime, TimeZone};
        use serde::Serializer;

        pub fn serialize<S: Serializer, Tz: TimeZone>(value: &Option<DateTime<Tz>>, s: S) -> Result<S::Ok, S::Error> {
            match value {
                Some(v) => s.serialize_str(&super::text(v)),
                None => s.serialize_none(),
            }
        }
    }

    #[cfg(test)]
    mod tests {
        use chrono::{TimeZone, Utc};

        #[test]
        fn as_java_writes_it() {
            let t = Utc.with_ymd_and_hms(2026, 10, 25, 2, 28, 28).unwrap();
            assert_eq!(super::text(&t), "2026-10-25T02:28:28Z");
            assert_eq!(super::text(&(t + chrono::Duration::microseconds(486282))), "2026-10-25T02:28:28.486282Z");
            assert_eq!(super::text(&(t + chrono::Duration::milliseconds(338))), "2026-10-25T02:28:28.338Z");
        }
    }
}

/// A decimal as a string with the scale of its column (`"12.5000"`)
pub fn scaled(d: rust_decimal::Decimal, scale: u32) -> String {
    let mut d = d.round_dp(scale);
    d.rescale(scale);
    d.to_string()
}
