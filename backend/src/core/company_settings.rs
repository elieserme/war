use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use serde_json::Value;
use sqlx::PgExecutor;
use utoipa::ToSchema;

use crate::core::error::AppResult;

#[derive(Debug, Clone, Serialize, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CompanySettings {
    #[serde(with = "rust_decimal::serde::str")]
    pub max_discount_percent_without_approval: Decimal,
    pub quote_validity_days: i32,
    pub default_warranty_days: i32,
    pub allow_negative_stock: bool,
    pub require_cash_session: bool,
}

#[derive(Debug, Default, Deserialize)]
#[serde(rename_all = "camelCase")]
struct StoredCompanySettings {
    max_discount_percent_without_approval: Option<Decimal>,
    quote_validity_days: Option<i32>,
    default_warranty_days: Option<i32>,
    allow_negative_stock: Option<bool>,
    require_cash_session: Option<bool>,
}

impl Default for CompanySettings {
    fn default() -> Self {
        Self {
            max_discount_percent_without_approval: Decimal::new(1000, 2),
            quote_validity_days: 15,
            default_warranty_days: 90,
            allow_negative_stock: false,
            require_cash_session: true,
        }
    }
}

impl CompanySettings {
    pub fn parse_json(val: &Value) -> Self {
        let mut s = Self::default();
        let Ok(stored) = serde_json::from_value::<StoredCompanySettings>(val.clone()) else {
            return s;
        };
        if let Some(v) = stored.max_discount_percent_without_approval {
            if !v.is_sign_negative() && v <= Decimal::from(100) {
                s.max_discount_percent_without_approval = v.round_dp(2);
            }
        }
        if let Some(v) = stored.quote_validity_days {
            if (1..=365).contains(&v) {
                s.quote_validity_days = v;
            }
        }
        if let Some(v) = stored.default_warranty_days {
            if (0..=3650).contains(&v) {
                s.default_warranty_days = v;
            }
        }
        if let Some(v) = stored.allow_negative_stock {
            s.allow_negative_stock = v;
        }
        if let Some(v) = stored.require_cash_session {
            s.require_cash_session = v;
        }
        s
    }

    pub async fn load<'e, E>(executor: E, tenant_id: &str) -> AppResult<Self>
    where
        E: PgExecutor<'e>,
    {
        let raw: Option<Value> =
            sqlx::query_scalar("SELECT settings FROM public.company WHERE id = $1")
                .bind(tenant_id)
                .fetch_optional(executor)
                .await?;
        Ok(raw.as_ref().map(Self::parse_json).unwrap_or_default())
    }

    pub fn to_json_value(&self) -> Value {
        serde_json::json!({
            "maxDiscountPercentWithoutApproval": format!("{:.2}", self.max_discount_percent_without_approval.round_dp(2)),
            "quoteValidityDays": self.quote_validity_days,
            "defaultWarrantyDays": self.default_warranty_days,
            "allowNegativeStock": self.allow_negative_stock,
            "requireCashSession": self.require_cash_session,
        })
    }
}
