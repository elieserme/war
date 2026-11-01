//! Customers and/or suppliers, person (CPF) or company (CNPJ), with their addresses and
//! contacts (03 §4). The document is optional, unique and kept without punctuation.

use async_trait::async_trait;
use axum::Router;
use axum::extract::{Path, State};
use axum::response::Response;
use axum::routing::get;
use rust_decimal::Decimal;
use serde_json::{Map, Value, json};

use super::catalog::PAYMENT_TERM;
use crate::core::access::Caller;
use crate::core::audit::Tx;
use crate::core::documents;
use crate::core::http::{self, Origin};
use crate::core::model::{Child, Default, Kind, Record, Transform, field};
use crate::core::problem::{ApiResult, Problem};
use crate::core::resource::{self, Hooks, Spec};
use crate::core::validation::{Rule, max};
use crate::state::AppState;

const STATES: &str =
    "AC|AL|AP|AM|BA|CE|DF|ES|GO|MA|MT|MS|MG|PA|PB|PR|PE|PI|RJ|RN|RS|RO|RR|SC|SP|SE|TO";

pub static PARTNER: Spec = Spec {
    entity: "Partner",
    table: "partner",
    permission: "partners",
    trash_permission: None,
    guard: None,
    fields: &[
        field("code", "code", Kind::Text).rules(&[max(50)]),
        // individual = PF (CPF), company = PJ (CNPJ)
        field("personType", "person_type", Kind::Text)
            .rules(&[Rule::NotNull, Rule::Pattern("individual|company", None)]),
        field("document", "document", Kind::Text).transform(Transform::Digits),
        // Name or legal name
        field("name", "name", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
        field("tradeName", "trade_name", Kind::Text).rules(&[max(255)]),
        field("stateRegistration", "state_registration", Kind::Text).rules(&[max(30)]),
        field("ieIndicator", "ie_indicator", Kind::Text)
            .rules(&[
                Rule::NotNull,
                Rule::Pattern("contributor|exempt|non_contributor", None),
            ])
            .or(Default::Text("non_contributor")),
        field(
            "municipalRegistration",
            "municipal_registration",
            Kind::Text,
        )
        .rules(&[max(30)]),
        field("birthDate", "birth_date", Kind::Date).rules(&[Rule::Past]),
        field("email", "email", Kind::Text)
            .rules(&[Rule::Email, max(255)])
            .transform(Transform::Email),
        field("phone", "phone", Kind::Text).rules(&[max(20)]),
        field("mobile", "mobile", Kind::Text).rules(&[max(20)]),
        field("whatsapp", "whatsapp", Kind::Text).rules(&[max(20)]),
        field("isCustomer", "is_customer", Kind::Bool).value(Default::Bool(true)),
        field("isSupplier", "is_supplier", Kind::Bool).value(Default::Bool(false)),
        field("creditLimit", "credit_limit", Kind::Decimal(2))
            .rules(&[Rule::DecimalMin("0", true), Rule::Digits(13, 2)])
            .value(Default::Decimal("0")),
        field(
            "defaultPaymentTermId",
            "default_payment_term_id",
            Kind::Uuid,
        ),
        field("notes", "notes", Kind::Text).rules(&[max(5000)]),
        field("tags", "tags", Kind::TextList)
            .rules(&[Rule::Elements(true, 50)])
            .or(Default::EmptyList),
        field("active", "active", Kind::Bool).value(Default::Bool(true)),
    ],
    // Items without id are created, missing ones are deleted (04 §5)
    children: &[
        Child {
            name: "addresses",
            table: "partner_address",
            parent_column: "partner_id",
            order: "id",
            fields: &[
                field("kind", "kind", Kind::Text)
                    .rules(&[
                        Rule::NotNull,
                        Rule::Pattern("main|billing|shipping|other", None),
                    ])
                    .or(Default::Text("main")),
                field("zipCode", "zip_code", Kind::Text)
                    .rules(&[Rule::Pattern("[0-9]{8}", Some("CEP deve ter 8 dígitos."))])
                    .transform(Transform::Digits),
                field("street", "street", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
                field("number", "number", Kind::Text).rules(&[max(20)]),
                field("complement", "complement", Kind::Text).rules(&[max(255)]),
                field("district", "district", Kind::Text).rules(&[max(255)]),
                field("city", "city", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
                field("cityIbgeCode", "city_ibge_code", Kind::Text)
                    .rules(&[Rule::Pattern("[0-9]{7}", None)]),
                field("state", "state", Kind::Text)
                    .rules(&[Rule::NotNull, Rule::Pattern(STATES, Some("UF inválida."))])
                    .transform(Transform::TrimUpper),
                field("country", "country", Kind::Text)
                    .rules(&[Rule::NotNull, Rule::Pattern("[A-Z]{2}", None)])
                    .or(Default::Text("BR")),
                field("isDefault", "is_default", Kind::Bool).value(Default::Bool(false)),
            ],
            rules: &[max(50)],
        },
        Child {
            name: "contacts",
            table: "partner_contact",
            parent_column: "partner_id",
            order: "id",
            fields: &[
                field("name", "name", Kind::Text).rules(&[Rule::NotBlank, max(255)]),
                field("role", "role", Kind::Text).rules(&[max(255)]),
                field("email", "email", Kind::Text)
                    .rules(&[Rule::Email, max(255)])
                    .transform(Transform::Email),
                field("phone", "phone", Kind::Text).rules(&[max(20)]),
                field("notes", "notes", Kind::Text).rules(&[max(5000)]),
            ],
            rules: &[max(50)],
        },
    ],
    search: &["name", "tradeName", "document", "email", "phone", "mobile"],
    extra: &[],
    hooks: &PartnerHooks,
};

struct PartnerHooks;

#[async_trait]
impl Hooks for PartnerHooks {
    async fn validate(
        &self,
        tx: &mut Tx,
        _: &Caller,
        record: &mut Record,
        _: Option<&Record>,
    ) -> ApiResult<()> {
        if !record.bool("isCustomer") && !record.bool("isSupplier") {
            return Err(Problem::field(
                "isCustomer",
                "O parceiro deve ser cliente, fornecedor ou ambos.",
            )
            .into());
        }
        if let Some(document) = record.text("document") {
            let individual = record.text("personType") == Some("individual");
            let valid = if individual {
                documents::is_valid_cpf(document)
            } else {
                documents::is_valid_cnpj(document)
            };
            if !valid {
                return Err(Problem::field(
                    "document",
                    if individual {
                        "CPF inválido."
                    } else {
                        "CNPJ inválido."
                    },
                )
                .into());
            }
        }
        if let Some(term) = record.uuid("defaultPaymentTermId") {
            let tenant = tx.tenant.clone();
            if !resource::exists(tx.db(), &PAYMENT_TERM, &tenant, term).await? {
                return Err(Problem::field(
                    "defaultPaymentTermId",
                    "Condição de pagamento não encontrada.",
                )
                .into());
            }
        }
        // At most one default address
        let default = PARTNER.children[0]
            .fields
            .iter()
            .position(|f| f.name == "isDefault")
            .expect("isDefault");
        if record.children[0]
            .iter()
            .filter(|a| a.values[default].as_bool() == Some(true))
            .count()
            > 1
        {
            return Err(Problem::field("addresses", "Só um endereço pode ser o padrão.").into());
        }
        Ok(())
    }

    // The default address first
    async fn present(
        &self,
        _: &AppState,
        _: &Caller,
        _: &Record,
        view: &mut Map<String, Value>,
    ) -> ApiResult<()> {
        if let Some(Value::Array(addresses)) = view.get_mut("addresses") {
            addresses.sort_by_key(|a| a.get("isDefault") != Some(&Value::Bool(true)));
        }
        Ok(())
    }
}

// The partner of a CPF or CNPJ, with or without punctuation
async fn lookup(
    State(state): State<AppState>,
    caller: Caller,
    origin: Origin,
) -> ApiResult<Response> {
    caller.require(&state, &PARTNER.action("read")).await?;
    let digits = origin
        .param("document")
        .and_then(documents::digits)
        .ok_or_else(|| Problem::field("document", "Informe o documento."))?;
    let mut conn = state.db.acquire().await?;
    let found = resource::records(&mut conn, &PARTNER, caller.company()?, |q| {
        q.push(" and document = ")
            .push_bind(digits)
            .push(" limit 1");
    })
    .await?;
    drop(conn);
    let partner = found.first().ok_or_else(Problem::not_found)?;
    Ok(http::ok(resource::present(&state, &caller, partner).await?))
}

type Totals = (Option<Decimal>, i64, Option<chrono::DateTime<chrono::Utc>>);

/// What the company did with the partner (04 §5): completed sales, confirmed receipts, what
/// is still to receive and pay (and how much of it is overdue), and the service orders not
/// yet delivered
async fn summary(
    State(state): State<AppState>,
    caller: Caller,
    Path(id): Path<String>,
) -> ApiResult<Response> {
    let id = http::path_id(&id)?;
    caller.require(&state, &PARTNER.action("read")).await?;
    let tenant = caller.company()?.to_string();
    let mut conn = state.db.acquire().await?;
    if !resource::exists(&mut conn, &PARTNER, &tenant, id).await? {
        return Err(Problem::not_found().into());
    }
    let (sold, sales, last_sale): Totals = sqlx::query_as(
        "select sum(total), count(*), max(completed_at) from sales_order
         where tenant_id = $1 and customer_id = $2 and status = 'completed'",
    )
    .bind(&tenant)
    .bind(id)
    .fetch_one(&mut *conn)
    .await?;
    let (purchased, receipts): (Option<Decimal>, i64) = sqlx::query_as(
        "select sum(total), count(*) from purchase_receipt
         where tenant_id = $1 and supplier_id = $2 and status = 'confirmed'",
    )
    .bind(&tenant)
    .bind(id)
    .fetch_one(&mut *conn)
    .await?;
    let (receivable, overdue, payable): (Option<Decimal>, Option<Decimal>, Option<Decimal>) =
        sqlx::query_as(
            "select sum(i.amount - i.paid_amount) filter (where t.kind = 'receivable'),
                    sum(i.amount - i.paid_amount) filter (where t.kind = 'receivable' and i.due_date < $3),
                    sum(i.amount - i.paid_amount) filter (where t.kind = 'payable')
             from financial_installment i join financial_title t on t.id = i.title_id
             where t.tenant_id = $1 and t.partner_id = $2 and i.status in ('open', 'partial')",
        )
        .bind(&tenant)
        .bind(id)
        .bind(crate::core::ids::today())
        .fetch_one(&mut *conn)
        .await?;
    let services: i64 = sqlx::query_scalar(
        "select count(*) from service_order where tenant_id = $1 and customer_id = $2
         and status not in ('delivered', 'cancelled')",
    )
    .bind(&tenant)
    .bind(id)
    .fetch_one(&mut *conn)
    .await?;
    let money = |value: Option<Decimal>| {
        crate::core::json::decimal(&value.unwrap_or_default().round_dp(2), 2)
    };
    Ok(http::ok(json!({
        "partnerId": id,
        "totalSold": money(sold),
        "salesCount": sales,
        "lastSaleAt": last_sale.map(|at| crate::core::json::instant(&at)),
        "totalPurchased": money(purchased),
        "receiptsCount": receipts,
        "openReceivable": money(receivable),
        "overdueReceivable": money(overdue),
        "openPayable": money(payable),
        "openServiceOrders": services,
    })))
}

pub fn routes() -> Router<AppState> {
    Router::new().nest(
        "/v1/partners",
        Router::new()
            .route("/lookup", get(lookup))
            .route("/{id}/summary", get(summary))
            .merge(resource::routes(&PARTNER)),
    )
}
