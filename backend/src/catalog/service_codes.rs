use std::collections::HashMap;
use std::sync::OnceLock;

use serde::{Deserialize, Serialize};
use utoipa::ToSchema;

const SERVICE_CODES_JSON: &str = include_str!("servicecodes.json");

#[derive(Debug, Clone, Deserialize, Serialize, ToSchema)]
pub struct ServiceCode {
    pub code: String,
    pub description: String,
    pub item: String,
}

struct ServiceCodeEntry {
    inner: ServiceCode,
    folded: String,
}

struct ServiceCodeIndex {
    entries: Vec<ServiceCodeEntry>,
    by_code: HashMap<String, usize>,
}

fn index() -> &'static ServiceCodeIndex {
    static INDEX: OnceLock<ServiceCodeIndex> = OnceLock::new();
    INDEX.get_or_init(|| {
        let parsed: Vec<ServiceCode> =
            serde_json::from_str(SERVICE_CODES_JSON).expect("valid embedded servicecodes.json");
        let mut by_code = HashMap::with_capacity(parsed.len());
        let mut entries = Vec::with_capacity(parsed.len());
        for (i, item) in parsed.into_iter().enumerate() {
            let folded = fold_pt(&format!("{} {}", item.description, item.item));
            by_code.insert(item.code.clone(), i);
            entries.push(ServiceCodeEntry { inner: item, folded });
        }
        ServiceCodeIndex { entries, by_code }
    })
}

/// Lowercases and folds Portuguese accents for accent-insensitive search.
pub fn fold_pt(text: &str) -> String {
    text.to_lowercase()
        .chars()
        .map(|c| match c {
            'á' | 'à' | 'â' | 'ã' | 'ä' => 'a',
            'é' | 'è' | 'ê' | 'ë' => 'e',
            'í' | 'ì' | 'î' | 'ï' => 'i',
            'ó' | 'ò' | 'ô' | 'õ' | 'ö' => 'o',
            'ú' | 'ù' | 'û' | 'ü' => 'u',
            'ç' => 'c',
            'ñ' => 'n',
            other => other,
        })
        .collect()
}

pub fn normalize_service_code(text: &str) -> String {
    text.chars().filter(|c| c.is_ascii_digit()).collect()
}

pub fn find_service_code(text: &str) -> Option<ServiceCode> {
    let idx = index();
    let code = normalize_service_code(text);
    idx.by_code.get(&code).map(|&i| idx.entries[i].inner.clone())
}

pub fn search_service_codes(query: &str, limit: usize) -> Vec<ServiceCode> {
    let idx = index();
    let q = query.trim();
    let digits = normalize_service_code(q);
    let by_code = !digits.is_empty()
        && q.chars()
            .all(|c| c.is_ascii_digit() || matches!(c, '.' | ' ' | '-'));
    let folded = fold_pt(q);
    let words: Vec<&str> = folded.split_whitespace().collect();

    let mut out = Vec::new();
    for entry in &idx.entries {
        let matched = if by_code {
            entry.inner.code.starts_with(&digits)
        } else {
            words.iter().all(|w| entry.folded.contains(w))
        };
        if matched {
            out.push(entry.inner.clone());
            if out.len() >= limit {
                break;
            }
        }
    }
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn loads_and_searches_service_codes() {
        let top = search_service_codes("", 5);
        assert_eq!(top.len(), 5);
        let first = &top[0];
        let found = find_service_code(&first.code).expect("code found");
        assert_eq!(found.code, first.code);
    }
}
