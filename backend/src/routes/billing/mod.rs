pub mod mercadopago;
pub mod service;

use std::collections::HashMap;
use std::sync::Arc;

use axum::{
    Json, Router,
    body::Bytes,
    extract::{Path, Query, State},
    http::HeaderMap,
    response::{IntoResponse, Response},
    routing::{get, post, put},
};
use chrono::{Duration, Utc};
use serde::{Deserialize, Serialize};
use serde_json::{Value, json};
use utoipa::ToSchema;
use uuid::Uuid;

use crate::AppState;
use crate::core::{
    auth::Caller,
    error::{AppError, AppResult, ValidationErrors},
    ids::{new_id, now_utc, only_digits},
    pagination::{PageQuery, PageResponse},
};

use self::mercadopago::{
    CreateMpPaymentInput, MercadoPagoClient, MpPayment, PaymentResultView, billing_unavailable,
    verify_webhook_signature,
};
use self::service::{
    INVOICE_COLUMNS, InvoiceRow, InvoiceView, PLAN_COLUMNS, PlanRow, PlanView, SubscriptionView,
    fits_plan, load_invoice, load_refunds, load_subscription, mark_paid, record_refund,
    reprice_open_invoices, settle_subscription,
};

pub fn router() -> Router<Arc<AppState>> {
    Router::new()
        .route("/v1/billing/subscription", get(get_subscription))
        .route("/v1/billing/plans", get(list_public_plans))
        .route("/v1/billing/subscription/plan", put(change_plan))
        .route("/v1/billing/invoices", get(list_invoices))
        .route("/v1/billing/invoices/{id}", get(get_invoice))
        .route("/v1/billing/invoices/{id}/checkout", get(checkout_invoice))
        .route("/v1/billing/invoices/{id}/payments", post(pay_invoice))
        .route("/v1/billing/invoices/{id}/confirm", post(confirm_invoice))
        .route("/v1/billing/mercadopago/webhook", post(mercadopago_webhook))
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ChangePlanInput {
    pub plan_id: Uuid,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PayInvoiceInput {
    pub payment_method_id: String,
    pub token: Option<String>,
    pub issuer_id: Option<String>,
    pub payer_email: Option<String>,
    pub payer_document_type: Option<String>,
    pub payer_document_number: Option<String>,
}

#[derive(Debug, Deserialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct ConfirmPaymentInput {
    pub payment_id: String,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct CheckoutView {
    pub public_key: String,
    pub invoice: InvoiceView,
    pub pending_payment: Option<PaymentResultView>,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct PayInvoiceResponse {
    pub payment: PaymentResultView,
    pub invoice: InvoiceView,
}

#[derive(Debug, Serialize, ToSchema)]
#[serde(rename_all = "camelCase")]
pub struct WebhookAck {
    pub received: bool,
}

fn require_active_member(caller: &Caller) -> AppResult<&str> {
    caller.active_company()
}

fn require_billing_manager(caller: &Caller) -> AppResult<&str> {
    caller.allow("billing.manage")
}

#[utoipa::path(
    get,
    path = "/v1/billing/subscription",
    tag = "Billing",
    responses((status = 200, body = SubscriptionView)),
    security(("Bearer" = []))
)]
pub async fn get_subscription(
    State(state): State<Arc<AppState>>,
    caller: Caller,
) -> AppResult<Json<SubscriptionView>> {
    let tenant = require_active_member(&caller)?;
    let mut conn = state.db.acquire().await?;
    let sub = load_subscription(&mut conn, tenant, false)
        .await?
        .ok_or_else(AppError::not_found)?;
    Ok(Json(sub.to_view()))
}

#[utoipa::path(
    get,
    path = "/v1/billing/plans",
    tag = "Billing",
    responses((status = 200, body = Vec<PlanView>)),
    security(("Bearer" = []))
)]
pub async fn list_public_plans(
    State(state): State<Arc<AppState>>,
    caller: Caller,
) -> AppResult<Json<Vec<PlanView>>> {
    let _tenant = require_active_member(&caller)?;
    let sql = format!(
        "SELECT {PLAN_COLUMNS} FROM public.plan p WHERE p.active AND p.public ORDER BY p.sort_order, p.price"
    );
    let rows: Vec<PlanRow> = sqlx::query_as(&sql).fetch_all(&state.db).await?;
    Ok(Json(rows.iter().map(PlanView::from).collect()))
}

#[utoipa::path(
    put,
    path = "/v1/billing/subscription/plan",
    tag = "Billing",
    request_body = ChangePlanInput,
    responses((status = 200, body = SubscriptionView)),
    security(("Bearer" = []))
)]
pub async fn change_plan(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Json(input): Json<ChangePlanInput>,
) -> AppResult<Json<SubscriptionView>> {
    let tenant = require_billing_manager(&caller)?;
    let now = now_utc();
    let mut tx = state.db.begin().await?;

    let sub = load_subscription(&mut tx, tenant, true)
        .await?
        .ok_or_else(AppError::not_found)?;
    if sub.status == "canceled" {
        return Err(AppError::conflict(
            "subscription_canceled",
            "A assinatura foi cancelada. Fale com o suporte.",
        ));
    }

    let target_sql =
        format!("SELECT {PLAN_COLUMNS} FROM public.plan p WHERE p.id = $1 AND p.active AND p.public");
    let target: PlanRow = sqlx::query_as(&target_sql)
        .bind(input.plan_id)
        .fetch_optional(&mut *tx)
        .await?
        .ok_or_else(|| AppError::invalid_reference("planId"))?;

    if target.id == sub.plan.id {
        sqlx::query("UPDATE public.subscription SET next_plan_id = NULL, updated_at = $1 WHERE company_id = $2")
            .bind(now)
            .bind(tenant)
            .execute(&mut *tx)
            .await?;
    } else if sub.status == "trialing" || target.price >= sub.plan.price {
        fits_plan(&target, sub.users, sub.stores)?;
        sqlx::query("UPDATE public.subscription SET plan_id = $1, next_plan_id = NULL, updated_at = $2 WHERE company_id = $3")
            .bind(target.id)
            .bind(now)
            .bind(tenant)
            .execute(&mut *tx)
            .await?;
    } else {
        fits_plan(&target, sub.users, sub.stores)?;
        sqlx::query("UPDATE public.subscription SET next_plan_id = $1, updated_at = $2 WHERE company_id = $3")
            .bind(target.id)
            .bind(now)
            .bind(tenant)
            .execute(&mut *tx)
            .await?;
    }

    let reloaded = load_subscription(&mut tx, tenant, false)
        .await?
        .ok_or_else(AppError::not_found)?;
    reprice_open_invoices(&mut tx, &reloaded, now, &state.settings.web_url).await?;
    let final_sub = load_subscription(&mut tx, tenant, false)
        .await?
        .ok_or_else(AppError::not_found)?;
    tx.commit().await?;

    Ok(Json(final_sub.to_view()))
}

#[utoipa::path(
    get,
    path = "/v1/billing/invoices",
    tag = "Billing",
    params(PageQuery),
    responses((status = 200, body = Vec<InvoiceView>)),
    security(("Bearer" = []))
)]
pub async fn list_invoices(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Query(query): Query<PageQuery>,
) -> AppResult<Response> {
    let tenant = require_billing_manager(&caller)?;
    let (page, size) = query.resolve()?;
    let total: i64 = sqlx::query_scalar(
        "SELECT COUNT(*) FROM public.invoice WHERE company_id = $1 AND status <> 'void'",
    )
    .bind(tenant)
    .fetch_one(&state.db)
    .await?;

    let sql = format!(
        "SELECT {INVOICE_COLUMNS} FROM public.invoice i WHERE i.company_id = $1 AND i.status <> 'void' ORDER BY i.period_start DESC, i.number DESC LIMIT $2 OFFSET $3"
    );
    let rows: Vec<InvoiceRow> = sqlx::query_as(&sql)
        .bind(tenant)
        .bind(size)
        .bind(page * size)
        .fetch_all(&state.db)
        .await?;
    let items: Vec<InvoiceView> = rows.iter().map(InvoiceView::from).collect();
    Ok(PageResponse::new(items, page, size, total, "/v1/billing/invoices").into_response())
}

#[utoipa::path(
    get,
    path = "/v1/billing/invoices/{id}",
    tag = "Billing",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = InvoiceView)),
    security(("Bearer" = []))
)]
pub async fn get_invoice(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<InvoiceView>> {
    let tenant = require_billing_manager(&caller)?;
    let mut conn = state.db.acquire().await?;
    let inv = load_invoice(&mut conn, id, Some(tenant))
        .await?
        .ok_or_else(AppError::not_found)?;
    let refunds = load_refunds(&mut conn, id).await?;
    let mut view = InvoiceView::from(&inv);
    view.refunds = Some(refunds);
    Ok(Json(view))
}

fn mp_client_for_checkout(state: &AppState) -> AppResult<MercadoPagoClient> {
    if state.settings.mercado_pago_public_key.trim().is_empty() {
        return Err(billing_unavailable());
    }
    MercadoPagoClient::from_settings(&state.settings).ok_or_else(billing_unavailable)
}

async fn waiting_pix(
    state: &AppState,
    mp: &MercadoPagoClient,
    inv: &InvoiceRow,
) -> AppResult<Option<MpPayment>> {
    let Some(ref pid) = inv.pending_payment_id else {
        return Ok(None);
    };
    let p = mp.get_payment(pid).await?;
    if p.status == "approved" {
        let _ = sync_payment(state, &p).await?;
        return Ok(None);
    }
    let valid_pix = p.waiting()
        && p.method() == "pix"
        && p.transaction_amount == inv.total
        && p.date_of_expiration
            .is_none_or(|exp| exp > Utc::now() + Duration::minutes(2));
    if valid_pix {
        Ok(Some(p))
    } else {
        Ok(None)
    }
}

#[utoipa::path(
    get,
    path = "/v1/billing/invoices/{id}/checkout",
    tag = "Billing",
    params(("id" = Uuid, Path)),
    responses((status = 200, body = CheckoutView)),
    security(("Bearer" = []))
)]
pub async fn checkout_invoice(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
) -> AppResult<Json<CheckoutView>> {
    let tenant = require_billing_manager(&caller)?;
    let mp = mp_client_for_checkout(&state)?;
    let mut conn = state.db.acquire().await?;
    let inv = load_invoice(&mut conn, id, Some(tenant))
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);

    if inv.status != "open" {
        return Err(AppError::conflict(
            "invoice_not_open",
            format!("A fatura {} não está em aberto.", inv.number),
        ));
    }
    let pending = waiting_pix(&state, &mp, &inv).await?;
    let mut conn = state.db.acquire().await?;
    let refreshed = load_invoice(&mut conn, id, Some(tenant))
        .await?
        .unwrap_or(inv);
    Ok(Json(CheckoutView {
        public_key: state.settings.mercado_pago_public_key.clone(),
        invoice: InvoiceView::from(&refreshed),
        pending_payment: pending.as_ref().map(PaymentResultView::from),
    }))
}

#[utoipa::path(
    post,
    path = "/v1/billing/invoices/{id}/payments",
    tag = "Billing",
    params(("id" = Uuid, Path)),
    request_body = PayInvoiceInput,
    responses((status = 200, body = PayInvoiceResponse)),
    security(("Bearer" = []))
)]
pub async fn pay_invoice(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<PayInvoiceInput>,
) -> AppResult<Json<PayInvoiceResponse>> {
    let tenant = require_billing_manager(&caller)?;
    let mp = mp_client_for_checkout(&state)?;

    let mut errs = ValidationErrors::default();
    let pm = input.payment_method_id.trim().to_string();
    if pm.is_empty() {
        errs.add("paymentMethodId", "Informe a forma de pagamento.");
    }
    if pm != "pix"
        && input
            .token
            .as_deref()
            .map(str::trim)
            .unwrap_or("")
            .is_empty()
    {
        errs.add("token", "Informe o token do cartão.");
    }
    errs.check()?;

    let mut conn = state.db.acquire().await?;
    let inv = load_invoice(&mut conn, id, Some(tenant))
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);

    if inv.status != "open" {
        return Err(AppError::conflict(
            "invoice_not_open",
            format!("A fatura {} não está em aberto.", inv.number),
        ));
    }

    if pm == "pix" {
        if let Some(existing_pix) = waiting_pix(&state, &mp, &inv).await? {
            return Ok(Json(PayInvoiceResponse {
                payment: PaymentResultView::from(&existing_pix),
                invoice: InvoiceView::from(&inv),
            }));
        }
    }

    let email = input
        .payer_email
        .as_deref()
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(ToOwned::to_owned)
        .unwrap_or_else(|| caller.email.clone());
    let doc_num = input
        .payer_document_number
        .as_deref()
        .and_then(only_digits);
    let doc_type = input
        .payer_document_type
        .as_deref()
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(ToOwned::to_owned)
        .or_else(|| {
            doc_num.as_ref().map(|d| {
                if d.len() == 11 {
                    "CPF".to_string()
                } else {
                    "CNPJ".to_string()
                }
            })
        });

    let idem_key = format!("inv-{}-{}", inv.id, new_id());
    let mp_req = CreateMpPaymentInput {
        payment_method_id: pm,
        token: input.token,
        issuer_id: input.issuer_id,
        email,
        document_type: doc_type,
        document_number: doc_num,
    };
    let payment = mp
        .create_payment(&state.settings, &inv, &mp_req, &idem_key)
        .await?;

    if payment.method() == "pix" && payment.waiting() {
        let _ = sqlx::query(
            "UPDATE public.invoice SET pending_payment_id = $2, updated_at = $3 WHERE id = $1 AND status = 'open'",
        )
        .bind(inv.id)
        .bind(payment.id_string())
        .bind(now_utc())
        .execute(&state.db)
        .await;
    }

    let updated = if payment.status == "approved" {
        sync_payment(&state, &payment).await?.0.unwrap_or(inv)
    } else {
        inv
    };

    Ok(Json(PayInvoiceResponse {
        payment: PaymentResultView::from(&payment),
        invoice: InvoiceView::from(&updated),
    }))
}

#[utoipa::path(
    post,
    path = "/v1/billing/invoices/{id}/confirm",
    tag = "Billing",
    params(("id" = Uuid, Path)),
    request_body = ConfirmPaymentInput,
    responses((status = 200, body = PayInvoiceResponse)),
    security(("Bearer" = []))
)]
pub async fn confirm_invoice(
    State(state): State<Arc<AppState>>,
    caller: Caller,
    Path(id): Path<Uuid>,
    Json(input): Json<ConfirmPaymentInput>,
) -> AppResult<Json<PayInvoiceResponse>> {
    let tenant = require_billing_manager(&caller)?;
    let mp = mp_client_for_checkout(&state)?;
    let pid = input.payment_id.trim();
    if pid.is_empty() || !pid.bytes().all(|b| b.is_ascii_digit()) {
        return Err(AppError::invalid("paymentId", "Identificador de pagamento inválido."));
    }

    let mut conn = state.db.acquire().await?;
    let inv = load_invoice(&mut conn, id, Some(tenant))
        .await?
        .ok_or_else(AppError::not_found)?;
    drop(conn);

    let payment = mp.get_payment(pid).await?;
    if payment.external_reference != inv.id.to_string() {
        return Err(AppError::invalid(
            "paymentId",
            "Este pagamento não pertence a esta fatura.",
        ));
    }
    let updated = sync_payment(&state, &payment).await?.0.unwrap_or(inv);
    Ok(Json(PayInvoiceResponse {
        payment: PaymentResultView::from(&payment),
        invoice: InvoiceView::from(&updated),
    }))
}

pub async fn sync_payment(
    state: &AppState,
    payment: &MpPayment,
) -> AppResult<(Option<InvoiceRow>, String)> {
    let Ok(inv_id) = Uuid::parse_str(payment.external_reference.trim()) else {
        return Ok((None, "external_reference is not an invoice".to_string()));
    };
    let mut conn = state.db.acquire().await?;
    let Some(initial) = load_invoice(&mut conn, inv_id, None).await? else {
        return Ok((None, "invoice not found".to_string()));
    };
    drop(conn);

    let now = now_utc();
    let mut tx = state.db.begin().await?;
    let mut sub = load_subscription(&mut tx, &initial.company_id, true).await?;
    let Some(mut inv) = load_invoice(&mut tx, inv_id, None).await? else {
        return Ok((None, "invoice not found".to_string()));
    };

    let pid = payment.id_string();
    let mut changed = false;
    let mut duplicate = false;
    let mut note = String::new();

    match payment.status.as_str() {
        "approved" => {
            if inv.status == "open" {
                if payment.transaction_amount < inv.total {
                    note = format!(
                        "payment {pid} approved for {:.2}, below invoice {} total {:.2}: ignored",
                        payment.transaction_amount, inv.number, inv.total
                    );
                    tracing::warn!(%note, "billing underpayment ignored");
                } else {
                    mark_paid(
                        &mut tx,
                        &mut inv,
                        payment.method(),
                        payment.transaction_amount,
                        Some(&pid),
                        None,
                        now,
                        &state.settings.web_url,
                    )
                    .await?;
                    if let Some(ref mut s) = sub {
                        changed = settle_subscription(
                            &mut tx,
                            s,
                            state.settings.billing_grace_days,
                            now,
                        )
                        .await?;
                    }
                }
            } else if inv.mp_payment_id.as_deref() != Some(pid.as_str()) {
                duplicate = true;
            }
        }
        "refunded" | "charged_back" => {
            if inv.status == "paid"
                && inv.mp_payment_id.as_deref() == Some(pid.as_str())
                && inv.refundable() > rust_decimal::Decimal::ZERO
            {
                let reason = if payment.status == "charged_back" {
                    "Contestação do pagamento (chargeback)"
                } else {
                    "Estornado no Mercado Pago"
                };
                let rest = inv.refundable();
                record_refund(&mut tx, &mut inv, rest, reason, None, None, now).await?;
            }
        }
        _ => {}
    }

    let final_inv = load_invoice(&mut tx, inv_id, None).await?;
    tx.commit().await?;

    if changed {
        state
            .access_cache
            .invalidate_tenant(&state.db, &initial.company_id)
            .await;
    }

    if duplicate {
        note = format!(
            "payment {pid} approved for invoice {}, which is {}: refunded",
            inv.number, inv.status
        );
        if let Some(mp) = MercadoPagoClient::from_settings(&state.settings) {
            let _ = mp
                .refund_payment(&pid, None, &format!("duplicate-{pid}"))
                .await?;
        }
    }

    Ok((final_inv, note))
}

#[utoipa::path(
    post,
    path = "/v1/billing/mercadopago/webhook",
    tag = "Billing",
    request_body = Value,
    responses((status = 200, body = WebhookAck))
)]
pub async fn mercadopago_webhook(
    State(state): State<Arc<AppState>>,
    headers: HeaderMap,
    Query(query): Query<HashMap<String, String>>,
    raw: Bytes,
) -> AppResult<Json<WebhookAck>> {
    let mp = MercadoPagoClient::from_settings(&state.settings).ok_or_else(billing_unavailable)?;
    let secret = state.settings.mercado_pago_webhook_secret.as_str();
    if secret.is_empty() {
        return Err(billing_unavailable());
    }

    let body_val: Value = if raw.is_empty() {
        json!({})
    } else {
        serde_json::from_slice(&raw)
            .map_err(|_| AppError::bad_request("O corpo não é um JSON."))?
    };

    let json_str = |v: Option<&Value>| -> String {
        match v {
            Some(Value::String(s)) => s.trim().to_string(),
            Some(Value::Number(n)) => n.to_string(),
            _ => String::new(),
        }
    };

    let mut topic = query
        .get("type")
        .cloned()
        .unwrap_or_else(|| json_str(body_val.get("type")));
    let mut data_id = query
        .get("data.id")
        .cloned()
        .unwrap_or_else(|| json_str(body_val.get("data").and_then(|d| d.get("id"))));
    if topic.is_empty() {
        topic = query.get("topic").cloned().unwrap_or_default();
        if let Some(id) = query.get("id") {
            data_id = id.clone();
        }
    }

    let request_id = headers
        .get("x-request-id")
        .and_then(|v| v.to_str().ok())
        .unwrap_or("");
    let sig = headers
        .get("x-signature")
        .and_then(|v| v.to_str().ok())
        .unwrap_or("");

    if !verify_webhook_signature(secret, sig, request_id, &data_id, now_utc()) {
        return Err(AppError::unauthorized(
            "invalid_signature",
            "A assinatura da notificação não confere.",
        ));
    }

    if topic == "payment" && !data_id.is_empty() && !data_id.bytes().all(|b| b.is_ascii_digit()) {
        return Err(AppError::bad_request("Identificador de pagamento inválido."));
    }

    let mut external_id = json_str(body_val.get("id"));
    if external_id.is_empty() {
        let action = json_str(body_val.get("action"));
        external_id = format!("{topic}:{data_id}:{action}:{request_id}");
    }

    let inserted: Option<Uuid> = sqlx::query_scalar(
        r#"
        INSERT INTO public.payment_event (id, provider, external_id, topic, resource_id, payload, received_at)
        VALUES ($1, 'mercadopago', $2, $3, NULLIF($4, ''), $5, now())
        ON CONFLICT (provider, external_id) DO NOTHING
        RETURNING id
        "#,
    )
    .bind(new_id())
    .bind(&external_id)
    .bind(&topic)
    .bind(&data_id)
    .bind(&body_val)
    .fetch_optional(&state.db)
    .await?;

    let event_id = match inserted {
        Some(id) => id,
        None => {
            let (processed, existing_id): (bool, Uuid) = sqlx::query_as(
                "SELECT processed_at IS NOT NULL, id FROM public.payment_event WHERE provider = 'mercadopago' AND external_id = $1",
            )
            .bind(&external_id)
            .fetch_one(&state.db)
            .await?;
            if processed {
                return Ok(Json(WebhookAck { received: true }));
            }
            existing_id
        }
    };

    if topic != "payment" || data_id.is_empty() {
        let _ = sqlx::query(
            "UPDATE public.payment_event SET processed_at = $2, error = 'ignored' WHERE id = $1",
        )
        .bind(event_id)
        .bind(now_utc())
        .execute(&state.db)
        .await;
        return Ok(Json(WebhookAck { received: true }));
    }

    match mp.get_payment(&data_id).await {
        Ok(payment) => match sync_payment(&state, &payment).await {
            Ok((_, note)) => {
                let _ = sqlx::query(
                    "UPDATE public.payment_event SET processed_at = $2, error = NULLIF($3, '') WHERE id = $1",
                )
                .bind(event_id)
                .bind(now_utc())
                .bind(&note)
                .execute(&state.db)
                .await;
                Ok(Json(WebhookAck { received: true }))
            }
            Err(err) => {
                let _ = sqlx::query("UPDATE public.payment_event SET error = $2 WHERE id = $1")
                    .bind(event_id)
                    .bind(err.to_string())
                    .execute(&state.db)
                    .await;
                Err(err)
            }
        },
        Err(err) => {
            let _ = sqlx::query("UPDATE public.payment_event SET error = $2 WHERE id = $1")
                .bind(event_id)
                .bind(err.to_string())
                .execute(&state.db)
                .await;
            Err(err)
        }
    }
}

#[cfg(test)]
mod tests {
    use super::mercadopago::*;
    use super::*;

    #[test]
    fn mercadopago_hmac_signature_verification() {
        let now = now_utc();
        let ts = now.timestamp();
        let secret = "mp-webhook-secret-test";
        let sig = sign_webhook(secret, "req-123", "987654321", ts);
        assert!(verify_webhook_signature(secret, &sig, "req-123", "987654321", now));
        assert!(!verify_webhook_signature("wrong-secret", &sig, "req-123", "987654321", now));
        assert!(!verify_webhook_signature(secret, &sig, "req-other", "987654321", now));
        // Expired > 5m
        let stale = sign_webhook(secret, "req-123", "987654321", ts - 600);
        assert!(!verify_webhook_signature(secret, &stale, "req-123", "987654321", now));
    }
}
