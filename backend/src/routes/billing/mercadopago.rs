use std::time::Duration as StdDuration;

use axum::http::StatusCode;
use chrono::{DateTime, Duration, Utc};
use hmac::{Hmac, Mac};
use reqwest::Client;
use rust_decimal::Decimal;
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use sha2::Sha256;

use crate::core::{
    config::Settings,
    error::{AppError, AppResult},
    ids::{now_utc, sao_paulo},
};

use super::service::InvoiceRow;

pub const PIX_MINUTES: i64 = 30;
pub const WEBHOOK_TOLERANCE_SECS: i64 = 300;

pub fn billing_unavailable() -> AppError {
    AppError::problem(
        StatusCode::SERVICE_UNAVAILABLE,
        "billing_unavailable",
        "Pagamento indisponível",
        "O pagamento on-line não está disponível no momento. Fale com o suporte.",
    )
}

fn provider_error(detail: impl std::fmt::Display) -> AppError {
    tracing::warn!(error = %detail, "mercadopago request failed");
    AppError::problem(
        StatusCode::BAD_GATEWAY,
        "payment_provider_error",
        "Falha no Mercado Pago",
        "O Mercado Pago não respondeu como esperado. Tente de novo em instantes.",
    )
}

pub struct MercadoPagoClient {
    base: String,
    token: String,
    http: Client,
}

#[derive(Debug, Clone, Deserialize)]
pub struct MpPayment {
    pub id: Value,
    #[serde(default)]
    pub status: String,
    #[serde(default)]
    pub status_detail: String,
    #[serde(default)]
    pub external_reference: String,
    #[serde(default)]
    pub transaction_amount: Decimal,
    #[serde(default)]
    pub payment_type_id: String,
    #[serde(default)]
    pub payment_method_id: String,
    pub date_approved: Option<DateTime<Utc>>,
    pub date_of_expiration: Option<DateTime<Utc>>,
    #[serde(default)]
    pub point_of_interaction: MpPointOfInteraction,
}

#[derive(Debug, Clone, Default, Deserialize)]
pub struct MpPointOfInteraction {
    #[serde(default)]
    pub transaction_data: MpTransactionData,
}

#[derive(Debug, Clone, Default, Deserialize)]
pub struct MpTransactionData {
    #[serde(default)]
    pub qr_code: String,
    #[serde(default)]
    pub qr_code_base64: String,
    #[serde(default)]
    pub ticket_url: String,
}

impl MpPayment {
    pub fn id_string(&self) -> String {
        match &self.id {
            Value::String(s) => s.clone(),
            Value::Number(n) => n.to_string(),
            _ => String::new(),
        }
    }

    pub fn waiting(&self) -> bool {
        matches!(
            self.status.as_str(),
            "pending" | "in_process" | "authorized"
        )
    }

    pub fn method(&self) -> &'static str {
        if self.payment_method_id == "pix" || self.payment_type_id == "bank_transfer" {
            "pix"
        } else if self.payment_type_id == "ticket" {
            "boleto"
        } else if self.payment_type_id == "credit_card" {
            "credit_card"
        } else if self.payment_type_id == "debit_card" {
            "debit_card"
        } else {
            "mercadopago"
        }
    }
}

#[derive(Debug, Clone, Deserialize)]
pub struct MpRefund {
    pub id: Value,
    #[serde(default)]
    pub amount: Decimal,
    #[serde(default)]
    pub status: String,
}

impl MpRefund {
    pub fn id_string(&self) -> String {
        match &self.id {
            Value::String(s) => s.clone(),
            Value::Number(n) => n.to_string(),
            _ => String::new(),
        }
    }
}

#[derive(Debug, Clone)]
pub struct CreateMpPaymentInput {
    pub payment_method_id: String,
    pub token: Option<String>,
    pub issuer_id: Option<String>,
    pub email: String,
    pub document_type: Option<String>,
    pub document_number: Option<String>,
}

#[derive(Debug, Clone, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PixInfoView {
    pub qr_code: String,
    pub qr_code_base64: String,
    pub ticket_url: String,
    pub expires_at: Option<DateTime<Utc>>,
}

#[derive(Debug, Clone, Serialize, utoipa::ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PaymentResultView {
    pub id: String,
    pub status: String,
    pub status_detail: String,
    pub payment_method: String,
    pub pix: Option<PixInfoView>,
}

impl From<&MpPayment> for PaymentResultView {
    fn from(p: &MpPayment) -> Self {
        let td = &p.point_of_interaction.transaction_data;
        let pix = if p.method() == "pix" && !td.qr_code.is_empty() {
            Some(PixInfoView {
                qr_code: td.qr_code.clone(),
                qr_code_base64: td.qr_code_base64.clone(),
                ticket_url: td.ticket_url.clone(),
                expires_at: p.date_of_expiration,
            })
        } else {
            None
        };
        Self {
            id: p.id_string(),
            status: p.status.clone(),
            status_detail: p.status_detail.clone(),
            payment_method: p.method().to_string(),
            pix,
        }
    }
}

impl MercadoPagoClient {
    pub fn from_settings(s: &Settings) -> Option<Self> {
        if s.mercado_pago_access_token.trim().is_empty() {
            return None;
        }
        let http = Client::builder()
            .timeout(StdDuration::from_secs(20))
            .build()
            .ok()?;
        Some(Self {
            base: s.mercado_pago_api_url.trim_end_matches('/').to_string(),
            token: s.mercado_pago_access_token.clone(),
            http,
        })
    }

    pub async fn create_payment(
        &self,
        settings: &Settings,
        inv: &InvoiceRow,
        req: &CreateMpPaymentInput,
        idempotency_key: &str,
    ) -> AppResult<MpPayment> {
        let mut payer = json!({ "email": req.email });
        if let (Some(dt), Some(dn)) = (&req.document_type, &req.document_number) {
            if !dn.is_empty() {
                payer["identification"] = json!({ "type": dt, "number": dn });
            }
        }
        let p_start = inv
            .period_start
            .with_timezone(&sao_paulo())
            .format("%d/%m/%Y");
        let p_end = inv
            .period_end
            .with_timezone(&sao_paulo())
            .format("%d/%m/%Y");
        let amount_f64: f64 = inv.total.round_dp(2).to_string().parse().unwrap_or(0.0);
        let mut body = json!({
            "transaction_amount": amount_f64,
            "description": format!("Plano {} — fatura {} ({} a {})", inv.plan_name, inv.number, p_start, p_end),
            "external_reference": inv.id.to_string(),
            "payment_method_id": req.payment_method_id,
            "payer": payer,
            "statement_descriptor": "DECISAO",
            "metadata": { "company_id": inv.company_id, "invoice_number": inv.number }
        });

        if req.payment_method_id == "pix" {
            let exp = (now_utc() + Duration::minutes(PIX_MINUTES))
                .with_timezone(&sao_paulo())
                .format("%Y-%m-%dT%H:%M:%S.000%:z")
                .to_string();
            body["date_of_expiration"] = Value::String(exp);
        } else {
            body["token"] = Value::String(req.token.clone().unwrap_or_default());
            body["installments"] = Value::from(1);
            if let Some(ref issuer) = req.issuer_id {
                if let Ok(n) = issuer.parse::<i64>() {
                    body["issuer_id"] = Value::from(n);
                }
            }
        }
        if !settings.mercado_pago_notification_url.is_empty() {
            body["notification_url"] = Value::String(settings.mercado_pago_notification_url.clone());
        }

        let resp = self
            .http
            .post(format!("{}/v1/payments", self.base))
            .bearer_auth(&self.token)
            .header("Accept", "application/json")
            .header("X-Idempotency-Key", idempotency_key)
            .json(&body)
            .send()
            .await
            .map_err(provider_error)?;

        let status = resp.status();
        let bytes = resp.bytes().await.map_err(provider_error)?;
        if status == StatusCode::BAD_REQUEST {
            tracing::warn!(
                body = %String::from_utf8_lossy(&bytes).chars().take(300).collect::<String>(),
                "mercadopago payment rejected"
            );
            return Err(AppError::problem(
                StatusCode::UNPROCESSABLE_ENTITY,
                "payment_rejected",
                "Pagamento recusado",
                "O Mercado Pago não aceitou os dados do pagamento. Confira o e-mail, o CPF ou CNPJ e o cartão.",
            ));
        }
        if !status.is_success() {
            return Err(provider_error(format!(
                "POST /v1/payments: {status} {}",
                String::from_utf8_lossy(&bytes)
                    .chars()
                    .take(300)
                    .collect::<String>()
            )));
        }
        let payment: MpPayment = serde_json::from_slice(&bytes).map_err(provider_error)?;
        if payment.id_string().is_empty() {
            return Err(provider_error("payment without id"));
        }
        Ok(payment)
    }

    pub async fn get_payment(&self, id: &str) -> AppResult<MpPayment> {
        let resp = self
            .http
            .get(format!(
                "{}/v1/payments/{}",
                self.base,
                urlencoding::encode(id)
            ))
            .bearer_auth(&self.token)
            .header("Accept", "application/json")
            .send()
            .await
            .map_err(provider_error)?;
        let status = resp.status();
        let bytes = resp.bytes().await.map_err(provider_error)?;
        if !status.is_success() {
            return Err(provider_error(format!("GET /v1/payments/{id}: {status}")));
        }
        serde_json::from_slice(&bytes).map_err(provider_error)
    }

    pub async fn refund_payment(
        &self,
        payment_id: &str,
        amount: Option<Decimal>,
        idempotency_key: &str,
    ) -> AppResult<MpRefund> {
        let mut body = serde_json::Map::new();
        if let Some(a) = amount {
            if let Ok(f) = a.round_dp(2).to_string().parse::<f64>() {
                body.insert("amount".into(), json!(f));
            }
        }
        let resp = self
            .http
            .post(format!(
                "{}/v1/payments/{}/refunds",
                self.base,
                urlencoding::encode(payment_id)
            ))
            .bearer_auth(&self.token)
            .header("Accept", "application/json")
            .header("X-Idempotency-Key", idempotency_key)
            .json(&Value::Object(body))
            .send()
            .await
            .map_err(provider_error)?;
        let status = resp.status();
        let bytes = resp.bytes().await.map_err(provider_error)?;
        if !status.is_success() {
            return Err(provider_error(format!(
                "POST /v1/payments/{payment_id}/refunds: {status}"
            )));
        }
        serde_json::from_slice(&bytes).map_err(provider_error)
    }
}

/// Verifies Mercado Pago `x-signature` (`ts=...,v1=...`) HMAC-SHA256 with 5-minute timestamp tolerance.
pub fn verify_webhook_signature(
    secret: &str,
    signature: &str,
    request_id: &str,
    data_id: &str,
    now: DateTime<Utc>,
) -> bool {
    if secret.is_empty() || signature.is_empty() {
        return false;
    }
    let mut ts = "";
    let mut v1 = "";
    for part in signature.split(',') {
        if let Some((k, v)) = part.trim().split_once('=') {
            match k.trim() {
                "ts" => ts = v.trim(),
                "v1" => v1 = v.trim(),
                _ => {}
            }
        }
    }
    if ts.is_empty() || v1.is_empty() {
        return false;
    }
    let Ok(n) = ts.parse::<i64>() else {
        return false;
    };
    let at = if n > 1_000_000_000_000 {
        DateTime::<Utc>::from_timestamp_millis(n)
    } else {
        DateTime::<Utc>::from_timestamp(n, 0)
    };
    let Some(at) = at else {
        return false;
    };
    let delta = (now - at).num_seconds().abs();
    if delta > WEBHOOK_TOLERANCE_SECS {
        return false;
    }

    let mut manifest = String::new();
    if !data_id.is_empty() {
        manifest.push_str("id:");
        manifest.push_str(&data_id.to_lowercase());
        manifest.push(';');
    }
    if !request_id.is_empty() {
        manifest.push_str("request-id:");
        manifest.push_str(request_id);
        manifest.push(';');
    }
    manifest.push_str("ts:");
    manifest.push_str(ts);
    manifest.push(';');

    type HmacSha256 = Hmac<Sha256>;
    let Ok(mut mac) = <HmacSha256 as Mac>::new_from_slice(secret.as_bytes()) else {
        return false;
    };
    mac.update(manifest.as_bytes());
    let Ok(given) = hex::decode(v1) else {
        return false;
    };
    mac.verify_slice(&given).is_ok()
}

pub fn sign_webhook(secret: &str, request_id: &str, data_id: &str, ts: i64) -> String {
    let manifest = format!(
        "id:{};request-id:{request_id};ts:{ts};",
        data_id.to_lowercase()
    );
    type HmacSha256 = Hmac<Sha256>;
    let mut mac = <HmacSha256 as Mac>::new_from_slice(secret.as_bytes()).expect("hmac key");
    mac.update(manifest.as_bytes());
    format!("ts={ts},v1={}", hex::encode(mac.finalize().into_bytes()))
}
