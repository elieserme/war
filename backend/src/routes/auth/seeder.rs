use std::collections::HashMap;

use chrono::{DateTime, Utc};
use serde_json::json;
use sqlx::{Postgres, Transaction};
use uuid::Uuid;

use crate::catalog::ROLES;
use crate::core::{
    error::AppResult,
    ids::{new_id, today_brt},
};
use crate::routes::users::RoleRef;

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

const PAYMENT_METHODS: &[(&str, &str, i32, i16, bool)] = &[
    ("Dinheiro", "cash", 0, 1, false),
    ("PIX", "pix", 0, 1, false),
    ("Cartão de débito", "debit_card", 1, 1, false),
    ("Cartão de crédito", "credit_card", 30, 12, false),
    ("Boleto", "bank_slip", 0, 1, true),
    ("Transferência", "bank_transfer", 0, 1, false),
    ("Crediário", "store_credit", 0, 12, true),
];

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

/// Seeds a newly created company with system roles, units, financial accounts, payment methods,
/// payment terms, chart of accounts, document sequences, headquarter store (`MATRIZ`) and
/// default warehouse (`D01`). Returns the `owner` RoleRef.
pub async fn seed_company(
    tx: &mut Transaction<'_, Postgres>,
    tenant_id: &str,
    actor: Option<Uuid>,
    now: DateTime<Utc>,
) -> AppResult<RoleRef> {
    let mut owner_role = RoleRef {
        id: Uuid::nil(),
        code: String::new(),
        name: String::new(),
    };

    for role in ROLES {
        let id = new_id();
        let perms: Vec<String> = role.permissions.iter().map(|s| (*s).to_string()).collect();
        sqlx::query(
            r#"
            INSERT INTO public.role (tenant_id, id, code, name, description, is_system, permission_codes, created_at, created_by, updated_at, updated_by)
            VALUES ($1, $2, $3, $4, $5, true, $6, $7, $8, $7, $8)
            "#,
        )
        .bind(tenant_id)
        .bind(id)
        .bind(role.code)
        .bind(role.name)
        .bind(role.description)
        .bind(&perms)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;

        if role.code == "owner" {
            owner_role = RoleRef {
                id,
                code: role.code.to_string(),
                name: role.name.to_string(),
            };
        }
    }

    for &(code, desc, decimals) in UNITS {
        sqlx::query(
            r#"
            INSERT INTO public.unit (tenant_id, id, code, description, decimals, created_at, created_by, updated_at, updated_by)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $6, $7)
            "#,
        )
        .bind(tenant_id)
        .bind(new_id())
        .bind(code)
        .bind(desc)
        .bind(decimals)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
    }

    let today = today_brt();
    let mut accounts: HashMap<&str, Uuid> = HashMap::new();
    for &(name, kind) in &[
        ("Caixa da loja", "cash"),
        ("Conta bancária", "checking"),
        ("Cartões a receber", "card_receivables"),
    ] {
        let id = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.financial_account (tenant_id, id, name, kind, opening_date, created_at, created_by, updated_at, updated_by)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $6, $7)
            "#,
        )
        .bind(tenant_id)
        .bind(id)
        .bind(name)
        .bind(kind)
        .bind(today)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
        accounts.insert(kind, id);
    }

    for (idx, &(name, kind, days, max_inst, receivable)) in PAYMENT_METHODS.iter().enumerate() {
        let acct = match kind {
            "cash" => accounts.get("cash").copied(),
            "pix" | "bank_transfer" => accounts.get("checking").copied(),
            "debit_card" | "credit_card" => accounts.get("card_receivables").copied(),
            _ => None,
        };
        sqlx::query(
            r#"
            INSERT INTO public.payment_method (
                tenant_id, id, name, kind, financial_account_id, days_to_settle, max_installments,
                generates_receivable, allows_change, sort_order, created_at, created_by, updated_at, updated_by
            )
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $11, $12)
            "#,
        )
        .bind(tenant_id)
        .bind(new_id())
        .bind(name)
        .bind(kind)
        .bind(acct)
        .bind(days)
        .bind(max_inst)
        .bind(receivable)
        .bind(kind == "cash")
        .bind((idx + 1) as i32)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
    }

    let terms = [
        ("À vista", json!([{"days": 0, "percent": "100"}])),
        ("30 dias", json!([{"days": 30, "percent": "100"}])),
        ("30/60", json!([{"days": 30, "percent": "50"}, {"days": 60, "percent": "50"}])),
        (
            "30/60/90",
            json!([
                {"days": 30, "percent": "33.3334"},
                {"days": 60, "percent": "33.3333"},
                {"days": 90, "percent": "33.3333"}
            ]),
        ),
    ];
    for (name, installments) in terms {
        sqlx::query(
            r#"
            INSERT INTO public.payment_term (tenant_id, id, name, installments, created_at, created_by, updated_at, updated_by)
            VALUES ($1, $2, $3, $4, $5, $6, $5, $6)
            "#,
        )
        .bind(tenant_id)
        .bind(new_id())
        .bind(name)
        .bind(&installments)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
    }

    let mut roots: HashMap<&str, (Uuid, &str)> = HashMap::new();
    for &(code, name, kind) in &[("1", "Receitas", "income"), ("2", "Despesas", "expense")] {
        let id = new_id();
        sqlx::query(
            r#"
            INSERT INTO public.financial_category (tenant_id, id, code, name, kind, is_system, created_at, created_by, updated_at, updated_by)
            VALUES ($1, $2, $3, $4, $5, true, $6, $7, $6, $7)
            "#,
        )
        .bind(tenant_id)
        .bind(id)
        .bind(code)
        .bind(name)
        .bind(kind)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
        roots.insert(code, (id, kind));
    }

    for &(root_code, code, name, dre_group) in CATEGORIES {
        let (parent_id, kind) = roots[root_code];
        sqlx::query(
            r#"
            INSERT INTO public.financial_category (tenant_id, id, parent_id, code, name, kind, dre_group, is_system, created_at, created_by, updated_at, updated_by)
            VALUES ($1, $2, $3, $4, $5, $6, $7, true, $8, $9, $8, $9)
            "#,
        )
        .bind(tenant_id)
        .bind(new_id())
        .bind(parent_id)
        .bind(code)
        .bind(name)
        .bind(kind)
        .bind(dre_group)
        .bind(now)
        .bind(actor)
        .execute(&mut **tx)
        .await?;
    }

    for &(key, prefix) in SEQUENCES {
        sqlx::query(
            r#"
            INSERT INTO public.document_sequence (tenant_id, key, prefix, padding, next_value)
            VALUES ($1, $2, $3, 6, 1)
            "#,
        )
        .bind(tenant_id)
        .bind(key)
        .bind(prefix)
        .execute(&mut **tx)
        .await?;
    }

    let store_id = new_id();
    let store_cnpj = if tenant_id.len() == 14 {
        Some(tenant_id)
    } else {
        None
    };
    sqlx::query(
        r#"
        INSERT INTO public.store (tenant_id, id, name, cnpj, is_headquarters, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, 'MATRIZ', $3, true, $4, $5, $4, $5)
        "#,
    )
    .bind(tenant_id)
    .bind(store_id)
    .bind(store_cnpj)
    .bind(now)
    .bind(actor)
    .execute(&mut **tx)
    .await?;

    sqlx::query(
        r#"
        INSERT INTO public.warehouse (tenant_id, id, store_id, code, name, is_default, allow_sale, active, created_at, created_by, updated_at, updated_by)
        VALUES ($1, $2, $3, 'D01', 'Principal', true, true, true, $4, $5, $4, $5)
        "#,
    )
    .bind(tenant_id)
    .bind(new_id())
    .bind(store_id)
    .bind(now)
    .bind(actor)
    .execute(&mut **tx)
    .await?;

    Ok(owner_role)
}
