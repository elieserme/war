//! The rows every new company starts with (02 §11), as the Java tenant migrations seed them:
//! the system roles, units, the cash and bank accounts, payment methods and terms, the chart
//! of accounts, the document numbering and the head office with its warehouse. Runs in the
//! signup transaction, without history.

use rust_decimal::Decimal;
use sea_orm::{ActiveValue::Set, EntityTrait};
use std::collections::HashMap;

use serde_json::json;
use uuid::Uuid;

use super::catalog::ROLES;
use crate::core::audit::Tx;
use crate::core::ids::{self, new_id};
use crate::core::problem::ApiResult;
use crate::entities::company::{
    document_sequence, financial_account, financial_category, payment_method, payment_term, role,
    store, unit, warehouse,
};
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

/// The audit columns of a seeded row: created and updated now by the actor
macro_rules! stamped {
    ($entity:ident { $($field:ident: $value:expr),* $(,)? }, $now:expr, $actor:expr) => {
        $entity::ActiveModel {
            created_at: Set(Some($now)),
            created_by: Set(Some($actor)),
            updated_at: Set(Some($now)),
            updated_by: Set(Some($actor)),
            $($field: Set($value),)*
            ..Default::default()
        }
    };
}

/// Adds the seed in the company of tx; answers the owner role, for the first membership
pub async fn seed(tx: &mut Tx, company_id: &str) -> ApiResult<RoleRef> {
    let (now, actor) = (tx.now, tx.actor);
    let mut owner = None;
    let mut roles = Vec::new();
    for (code, name, description, permissions) in ROLES {
        let id = new_id();
        roles.push(stamped!(
            role {
                id: id,
                code: code.to_string(),
                name: name.to_string(),
                description: Some(description.to_string()),
                is_system: true,
                permission_codes: permissions.iter().map(|p| p.to_string()).collect(),
            },
            now,
            actor
        ));
        if *code == "owner" {
            owner = Some(RoleRef {
                id,
                code: code.to_string(),
                name: name.to_string(),
            });
        }
    }
    role::Entity::insert_many(roles)
        .exec_without_returning(tx.db())
        .await?;
    unit::Entity::insert_many(UNITS.iter().map(|(code, description, decimals)| {
        stamped!(
            unit {
                id: new_id(),
                code: code.to_string(),
                description: description.to_string(),
                decimals: *decimals,
            },
            now,
            actor
        )
    }))
    .exec_without_returning(tx.db())
    .await?;
    let mut accounts = HashMap::new();
    let mut rows = Vec::new();
    for (name, kind) in [
        ("Caixa da loja", "cash"),
        ("Conta bancária", "checking"),
        ("Cartões a receber", "card_receivables"),
    ] {
        let id = new_id();
        rows.push(stamped!(
            financial_account {
                id: id,
                name: name.to_string(),
                kind: kind.to_string(),
                opening_balance: Decimal::new(0, 2),
                opening_date: ids::today(),
                current_balance: Decimal::new(0, 2),
            },
            now,
            actor
        ));
        accounts.insert(kind, id);
    }
    financial_account::Entity::insert_many(rows)
        .exec_without_returning(tx.db())
        .await?;
    payment_method::Entity::insert_many(METHODS.iter().enumerate().map(
        |(order, (name, kind, days, installments, receivable))| {
            let account: Option<Uuid> = match *kind {
                "cash" => accounts.get("cash").copied(),
                "pix" | "bank_transfer" => accounts.get("checking").copied(),
                "debit_card" | "credit_card" => accounts.get("card_receivables").copied(),
                _ => None,
            };
            stamped!(
                payment_method {
                    id: new_id(),
                    name: name.to_string(),
                    kind: kind.to_string(),
                    financial_account_id: account,
                    fee_percent: Decimal::new(0, 4),
                    days_to_settle: *days,
                    max_installments: *installments,
                    generates_receivable: *receivable,
                    allows_change: *kind == "cash",
                    available_in_pos: true,
                    sort_order: order as i32 + 1,
                    active: true,
                },
                now,
                actor
            )
        },
    ))
    .exec_without_returning(tx.db())
    .await?;
    payment_term::Entity::insert_many(TERMS.iter().map(|(name, installments)| {
        let list: Vec<_> = installments
            .iter()
            .map(|(days, percent)| json!({"days": days, "percent": percent}))
            .collect();
        stamped!(
            payment_term {
                id: new_id(),
                name: name.to_string(),
                installments: json!(list),
                active: true,
            },
            now,
            actor
        )
    }))
    .exec_without_returning(tx.db())
    .await?;
    // The two roots first: the categories point at them
    let category = |id, parent, code: &str, name: &str, kind: &str, dre: Option<&str>| {
        stamped!(
            financial_category {
                id: id,
                parent_id: parent,
                code: Some(code.to_string()),
                name: name.to_string(),
                kind: kind.to_string(),
                dre_group: dre.map(str::to_string),
                is_system: true,
                active: true,
            },
            now,
            actor
        )
    };
    let mut roots = HashMap::new();
    let mut rows = Vec::new();
    for (code, name, kind) in [("1", "Receitas", "income"), ("2", "Despesas", "expense")] {
        let id = new_id();
        rows.push(category(id, None, code, name, kind, None));
        roots.insert(code, (id, kind));
    }
    financial_category::Entity::insert_many(rows)
        .exec_without_returning(tx.db())
        .await?;
    financial_category::Entity::insert_many(CATEGORIES.iter().map(|(parent, code, name, dre)| {
        let (parent_id, kind) = roots[parent];
        category(new_id(), Some(parent_id), code, name, kind, Some(dre))
    }))
    .exec_without_returning(tx.db())
    .await?;
    document_sequence::Entity::insert_many(SEQUENCES.iter().map(|(key, prefix)| {
        document_sequence::ActiveModel {
            key: Set(key.to_string()),
            prefix: Set(prefix.to_string()),
            padding: Set(6),
            next_value: Set(1),
        }
    }))
    .exec_without_returning(tx.db())
    .await?;
    let head_office = new_id();
    store::Entity::insert(stamped!(
        store {
            id: head_office,
            name: "MATRIZ".to_string(),
            cnpj: (company_id.len() == 14).then(|| company_id.to_string()),
        },
        now,
        actor
    ))
    .exec_without_returning(tx.db())
    .await?;
    warehouse::Entity::insert(stamped!(
        warehouse {
            id: new_id(),
            store_id: head_office,
            code: "D01".to_string(),
            name: "Principal".to_string(),
            is_default: true,
            allow_sale: true,
            active: true,
        },
        now,
        actor
    ))
    .exec_without_returning(tx.db())
    .await?;
    Ok(owner.expect("the catalog has the owner role"))
}
