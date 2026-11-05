//! The rows every new company starts with (02 §11), as the Java tenant migrations seed them:
//! the system roles, units, the cash and bank accounts, payment methods and terms, the chart
//! of accounts, the document numbering and the head office with its warehouse. Runs in the
//! signup transaction, without history.

use std::collections::HashMap;

use serde_json::json;
use uuid::Uuid;

use super::catalog::ROLES;
use crate::core::audit::Tx;
use crate::core::ids::{self, new_id};
use crate::core::problem::ApiResult;
use crate::users::members::RoleRef;

const UNITS: &[(&str, &str, i16)] = &[
    ("UN", "Unidade", 0),
    ("KG", "Quilograma", 3),
    ("G", "Grama", 0),
    ("L", "Litro", 3),
    ("ML", "Mililitro", 0),
    ("M", "Metro", 2),
    ("M2", "Metro quadrado", 2),
    ("CX", "Caixa", 0),
    ("PC", "Peça", 0),
    ("PAR", "Par", 0),
    ("HR", "Hora", 2),
];

// (name, kind, days to settle, max installments, generates a receivable)
const METHODS: &[(&str, &str, i32, i16, bool)] = &[
    ("Dinheiro", "cash", 0, 1, false),
    ("PIX", "pix", 0, 1, false),
    ("Cartão de débito", "debit_card", 1, 1, false),
    ("Cartão de crédito", "credit_card", 30, 12, false),
    ("Boleto", "bank_slip", 0, 1, true),
    ("Transferência", "bank_transfer", 0, 1, false),
    ("Crediário", "store_credit", 0, 12, true),
];

// (name, [(days, percent)])
const TERMS: &[(&str, &[(i32, &str)])] = &[
    ("À vista", &[(0, "100")]),
    ("30 dias", &[(30, "100")]),
    ("30/60", &[(30, "50"), (60, "50")]),
    (
        "30/60/90",
        &[(30, "33.3334"), (60, "33.3333"), (90, "33.3333")],
    ),
];

// (parent, code, name, DRE group)
const CATEGORIES: &[(&str, &str, &str, &str)] = &[
    ("1", "1.01", "Vendas de mercadorias", "gross_revenue"),
    ("1", "1.02", "Prestação de serviços", "gross_revenue"),
    ("1", "1.03", "Outras receitas", "other"),
    ("2", "2.01", "Compras de mercadorias", "cogs"),
    ("2", "2.02", "Fornecedores", "operating_expenses"),
    ("2", "2.03", "Salários", "operating_expenses"),
    ("2", "2.04", "Pró-labore", "operating_expenses"),
    ("2", "2.05", "Aluguel", "operating_expenses"),
    ("2", "2.06", "Energia", "operating_expenses"),
    ("2", "2.07", "Água", "operating_expenses"),
    ("2", "2.08", "Internet/Telefone", "operating_expenses"),
    ("2", "2.09", "Impostos (DAS)", "deductions"),
    ("2", "2.10", "Tarifas bancárias", "financial_expenses"),
    ("2", "2.11", "Taxas de cartão", "financial_expenses"),
    ("2", "2.12", "Marketing", "operating_expenses"),
    ("2", "2.13", "Manutenção", "operating_expenses"),
    ("2", "2.14", "Outras despesas", "other"),
];

const SEQUENCES: &[(&str, &str)] = &[
    ("sales_order", "PV-"),
    ("sales_quote", "ORC-"),
    ("purchase_order", "PC-"),
    ("purchase_receipt", "REC-"),
    ("service_order", "OS-"),
    ("financial_title", "TIT-"),
    ("stock_transfer", "TRF-"),
    ("inventory_count", "INV-"),
];

/// Adds the seed in the company of tx; answers the owner role, for the first membership
pub async fn seed(tx: &mut Tx, company_id: &str) -> ApiResult<RoleRef> {
    let tenant = tx.tenant.clone();
    let (now, actor) = (tx.now, tx.actor);
    let mut owner = None;
    for (code, name, description, permissions) in ROLES {
        let id = new_id();
        sqlx::query(
            "insert into role (id, tenant_id, created_at, created_by, updated_at, updated_by, code, name, description, is_system,
                 permission_codes) values ($1, $2, $3, $4, $3, $4, $5, $6, $7, true, $8)",
        )
        .bind(id)
        .bind(&tenant)
        .bind(now)
        .bind(actor)
        .bind(code)
        .bind(name)
        .bind(description)
        .bind(permissions.iter().map(|p| p.to_string()).collect::<Vec<_>>())
        .execute(tx.db())
        .await?;
        if *code == "owner" {
            owner = Some(RoleRef {
                id,
                code: code.to_string(),
                name: name.to_string(),
            });
        }
    }
    for (code, description, decimals) in UNITS {
        sqlx::query(
            "insert into unit (id, tenant_id, created_at, created_by, updated_at, updated_by, code, description, decimals)
             values ($1, $2, $3, $4, $3, $4, $5, $6, $7)",
        )
        .bind(new_id())
        .bind(&tenant)
        .bind(now)
        .bind(actor)
        .bind(code)
        .bind(description)
        .bind(decimals)
        .execute(tx.db())
        .await?;
    }
    let mut accounts = HashMap::new();
    for (name, kind) in [
        ("Caixa da loja", "cash"),
        ("Conta bancária", "checking"),
        ("Cartões a receber", "card_receivables"),
    ] {
        let id = new_id();
        sqlx::query(
            "insert into financial_account (id, tenant_id, created_at, created_by, updated_at, updated_by, name, kind,
                 opening_balance, opening_date, current_balance) values ($1, $2, $3, $4, $3, $4, $5, $6, 0.00, $7, 0.00)",
        )
        .bind(id)
        .bind(&tenant)
        .bind(now)
        .bind(actor)
        .bind(name)
        .bind(kind)
        .bind(ids::today())
        .execute(tx.db())
        .await?;
        accounts.insert(kind, id);
    }
    for (order, (name, kind, days, installments, receivable)) in METHODS.iter().enumerate() {
        let account: Option<Uuid> = match *kind {
            "cash" => accounts.get("cash").copied(),
            "pix" | "bank_transfer" => accounts.get("checking").copied(),
            "debit_card" | "credit_card" => accounts.get("card_receivables").copied(),
            _ => None,
        };
        sqlx::query(
            "insert into payment_method (id, tenant_id, created_at, created_by, updated_at, updated_by, name, kind,
                 financial_account_id, fee_percent, days_to_settle, max_installments, generates_receivable, allows_change,
                 available_in_pos, sort_order, active)
             values ($1, $2, $3, $4, $3, $4, $5, $6, $7, 0.0000, $8, $9, $10, $11, true, $12, true)",
        )
        .bind(new_id())
        .bind(&tenant)
        .bind(now)
        .bind(actor)
        .bind(name)
        .bind(kind)
        .bind(account)
        .bind(days)
        .bind(installments)
        .bind(receivable)
        .bind(*kind == "cash")
        .bind(order as i32 + 1)
        .execute(tx.db())
        .await?;
    }
    for (name, installments) in TERMS {
        let list: Vec<_> = installments
            .iter()
            .map(|(days, percent)| json!({"days": days, "percent": percent}))
            .collect();
        sqlx::query(
            "insert into payment_term (id, tenant_id, created_at, created_by, updated_at, updated_by, name, installments, active)
             values ($1, $2, $3, $4, $3, $4, $5, $6, true)",
        )
        .bind(new_id())
        .bind(&tenant)
        .bind(now)
        .bind(actor)
        .bind(name)
        .bind(sqlx::types::Json(list))
        .execute(tx.db())
        .await?;
    }
    let mut roots = HashMap::new();
    for (code, name, kind) in [("1", "Receitas", "income"), ("2", "Despesas", "expense")] {
        let id = new_id();
        category(tx, id, None, code, name, kind, None).await?;
        roots.insert(code, (id, kind));
    }
    for (parent, code, name, dre) in CATEGORIES {
        let (parent_id, kind) = roots[parent];
        category(tx, new_id(), Some(parent_id), code, name, kind, Some(dre)).await?;
    }
    for (key, prefix) in SEQUENCES {
        sqlx::query("insert into document_sequence (tenant_id, key, prefix, padding, next_value) values ($1, $2, $3, 6, 1)")
            .bind(&tenant)
            .bind(key)
            .bind(prefix)
            .execute(tx.db())
            .await?;
    }
    let store = new_id();
    sqlx::query(
        "insert into store (id, tenant_id, created_at, created_by, updated_at, updated_by, name, cnpj)
         values ($1, $2, $3, $4, $3, $4, 'MATRIZ', $5)",
    )
    .bind(store)
    .bind(&tenant)
    .bind(now)
    .bind(actor)
    .bind((company_id.len() == 14).then_some(company_id))
    .execute(tx.db())
    .await?;
    sqlx::query(
        "insert into warehouse (id, tenant_id, created_at, created_by, updated_at, updated_by, store_id, code, name, is_default,
             allow_sale, active) values ($1, $2, $3, $4, $3, $4, $5, 'D01', 'Principal', true, true, true)",
    )
    .bind(new_id())
    .bind(&tenant)
    .bind(now)
    .bind(actor)
    .bind(store)
    .execute(tx.db())
    .await?;
    Ok(owner.expect("the catalog has the owner role"))
}

async fn category(
    tx: &mut Tx,
    id: Uuid,
    parent: Option<Uuid>,
    code: &str,
    name: &str,
    kind: &str,
    dre_group: Option<&str>,
) -> ApiResult<()> {
    let tenant = tx.tenant.clone();
    let (now, actor) = (tx.now, tx.actor);
    sqlx::query(
        "insert into financial_category (id, tenant_id, created_at, created_by, updated_at, updated_by, parent_id, code, name,
             kind, dre_group, is_system, active) values ($1, $2, $3, $4, $3, $4, $5, $6, $7, $8, $9, true, true)",
    )
    .bind(id)
    .bind(&tenant)
    .bind(now)
    .bind(actor)
    .bind(parent)
    .bind(code)
    .bind(name)
    .bind(kind)
    .bind(dre_group)
    .execute(tx.db())
    .await?;
    Ok(())
}
