//! The rows every new company starts with (02 §11): the system roles, units, the cash and
//! bank accounts, payment methods and terms, the chart of accounts, the document numbering
//! and the head office with its warehouse. Written in the signup transaction, in the new
//! company, without history.

use std::collections::HashMap;

use entity::{document_sequence, financial_account, financial_category, payment_method, payment_term, role, store, unit, warehouse};
use rust_decimal::Decimal;
use sea_orm::{ActiveValue::Set, ConnectionTrait, DbErr, EntityTrait};
use uuid::Uuid;

use crate::catalog;
use crate::clock;
use crate::memberships::RoleRef;

const UNITS: [(&str, &str, i16); 11] = [
    ("UN", "Unidade", 0), ("KG", "Quilograma", 3), ("G", "Grama", 0), ("L", "Litro", 3), ("ML", "Mililitro", 0),
    ("M", "Metro", 2), ("M2", "Metro quadrado", 2), ("CX", "Caixa", 0), ("PC", "Peça", 0), ("PAR", "Par", 0), ("HR", "Hora", 2),
];

/// Name, kind, days to settle, installments, generates a receivable
const METHODS: [(&str, &str, i32, i16, bool); 7] = [
    ("Dinheiro", "cash", 0, 1, false),
    ("PIX", "pix", 0, 1, false),
    ("Cartão de débito", "debit_card", 1, 1, false),
    ("Cartão de crédito", "credit_card", 30, 12, false),
    ("Boleto", "bank_slip", 0, 1, true),
    ("Transferência", "bank_transfer", 0, 1, false),
    ("Crediário", "store_credit", 0, 12, true),
];

const TERMS: [(&str, &str); 4] = [
    ("À vista", r#"[{"days":0,"percent":"100"}]"#),
    ("30 dias", r#"[{"days":30,"percent":"100"}]"#),
    ("30/60", r#"[{"days":30,"percent":"50"},{"days":60,"percent":"50"}]"#),
    ("30/60/90", r#"[{"days":30,"percent":"33.3334"},{"days":60,"percent":"33.3333"},{"days":90,"percent":"33.3333"}]"#),
];

/// Root, code, name, DRE group
const CATEGORIES: [(&str, &str, &str, &str); 17] = [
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

const SEQUENCES: [(&str, &str); 8] = [
    ("sales_order", "PV-"), ("sales_quote", "ORC-"), ("purchase_order", "PC-"), ("purchase_receipt", "REC-"),
    ("service_order", "OS-"), ("financial_title", "TIT-"), ("stock_transfer", "TRF-"), ("inventory_count", "INV-"),
];

/// Seeds the company (the transaction is in it); answers the owner role
pub async fn seed(db: &impl ConnectionTrait, company: &str) -> Result<RoleRef, DbErr> {
    let now = Some(clock::now());
    let t = || Set(company.to_string());
    let mut owner = None;
    let roles = catalog::ROLES.iter().map(|r| {
        let id = Uuid::now_v7();
        if r.code == catalog::OWNER {
            owner = Some(RoleRef { id, code: r.code.into(), name: r.name.into() });
        }
        role::ActiveModel {
            tenant_id: t(), id: Set(id), code: Set(r.code.into()), name: Set(r.name.into()),
            description: Set(Some(r.description.into())), is_system: Set(true),
            permission_codes: Set(r.permissions.iter().map(|p| p.to_string()).collect()),
            created_at: Set(now), created_by: Set(None), updated_at: Set(now), updated_by: Set(None),
        }
    }).collect::<Vec<_>>();
    role::Entity::insert_many(roles).exec_without_returning(db).await?;
    unit::Entity::insert_many(UNITS.iter().map(|(code, description, decimals)| unit::ActiveModel {
        tenant_id: t(), id: Set(Uuid::now_v7()), code: Set((*code).into()), description: Set((*description).into()),
        decimals: Set(*decimals), created_at: Set(now), created_by: Set(None), updated_at: Set(now), updated_by: Set(None),
    }))
    .exec_without_returning(db)
    .await?;
    let zero2 = Decimal::new(0, 2);
    let mut accounts = HashMap::new();
    let mut rows = Vec::new();
    for (name, kind) in [("Caixa da loja", "cash"), ("Conta bancária", "checking"), ("Cartões a receber", "card_receivables")] {
        let id = Uuid::now_v7();
        accounts.insert(kind, id);
        rows.push(financial_account::ActiveModel {
            tenant_id: t(), id: Set(id), name: Set(name.into()), kind: Set(kind.into()), store_id: Set(None),
            bank_code: Set(None), bank_name: Set(None), agency: Set(None), account_number: Set(None), pix_key: Set(None),
            opening_balance: Set(zero2), opening_date: Set(clock::today()), current_balance: Set(zero2), color: Set(None),
            active: Set(true), created_at: Set(now), created_by: Set(None), updated_at: Set(now), updated_by: Set(None),
        });
    }
    financial_account::Entity::insert_many(rows).exec_without_returning(db).await?;
    payment_method::Entity::insert_many(METHODS.iter().enumerate().map(|(i, (name, kind, days, installments, receivable))| {
        let account = match *kind {
            "cash" => accounts.get("cash").copied(),
            "pix" | "bank_transfer" => accounts.get("checking").copied(),
            "debit_card" | "credit_card" => accounts.get("card_receivables").copied(),
            _ => None,
        };
        payment_method::ActiveModel {
            tenant_id: t(), id: Set(Uuid::now_v7()), name: Set((*name).into()), kind: Set((*kind).into()),
            financial_account_id: Set(account), fee_percent: Set(Decimal::new(0, 4)), days_to_settle: Set(*days),
            max_installments: Set(*installments), generates_receivable: Set(*receivable), allows_change: Set(*kind == "cash"),
            available_in_pos: Set(true), sort_order: Set(i as i32 + 1), active: Set(true),
            created_at: Set(now), created_by: Set(None), updated_at: Set(now), updated_by: Set(None),
        }
    }))
    .exec_without_returning(db)
    .await?;
    payment_term::Entity::insert_many(TERMS.iter().map(|(name, installments)| payment_term::ActiveModel {
        tenant_id: t(), id: Set(Uuid::now_v7()), name: Set((*name).into()),
        installments: Set(serde_json::from_str(installments).expect("term installments")), active: Set(true),
        created_at: Set(now), created_by: Set(None), updated_at: Set(now), updated_by: Set(None),
    }))
    .exec_without_returning(db)
    .await?;
    let mut categories = Vec::new();
    let mut roots = HashMap::new();
    for (code, name, kind) in [("1", "Receitas", "income"), ("2", "Despesas", "expense")] {
        let id = Uuid::now_v7();
        roots.insert(code, (id, kind));
        categories.push(category(company, id, None, code, name, kind, None, now));
    }
    for (root, code, name, dre) in CATEGORIES {
        let (parent, kind) = roots[root];
        categories.push(category(company, Uuid::now_v7(), Some(parent), code, name, kind, Some(dre), now));
    }
    financial_category::Entity::insert_many(categories).exec_without_returning(db).await?;
    document_sequence::Entity::insert_many(SEQUENCES.iter().map(|(key, prefix)| document_sequence::ActiveModel {
        tenant_id: t(), key: Set((*key).into()), prefix: Set((*prefix).into()), padding: Set(6), next_value: Set(1),
    }))
    .exec_without_returning(db)
    .await?;
    let store = Uuid::now_v7();
    store::Entity::insert(store::ActiveModel {
        tenant_id: t(), id: Set(store), name: Set("MATRIZ".into()),
        cnpj: Set((company.len() == 14).then(|| company.to_string())),
        created_at: Set(now), created_by: Set(None), updated_at: Set(now), updated_by: Set(None),
    })
    .exec_without_returning(db)
    .await?;
    warehouse::Entity::insert(warehouse::ActiveModel {
        tenant_id: t(), id: Set(Uuid::now_v7()), store_id: Set(store), code: Set("D01".into()), name: Set("Principal".into()),
        is_default: Set(true), allow_sale: Set(true), active: Set(true),
        created_at: Set(now), created_by: Set(None), updated_at: Set(now), updated_by: Set(None),
    })
    .exec_without_returning(db)
    .await?;
    Ok(owner.expect("the owner role"))
}

#[allow(clippy::too_many_arguments)]
fn category(company: &str, id: Uuid, parent: Option<Uuid>, code: &str, name: &str, kind: &str, dre: Option<&str>,
    now: Option<clock::Instant>) -> financial_category::ActiveModel {
    financial_category::ActiveModel {
        tenant_id: Set(company.to_string()), id: Set(id), parent_id: Set(parent), code: Set(Some(code.into())),
        name: Set(name.into()), kind: Set(kind.into()), dre_group: Set(dre.map(str::to_string)), is_system: Set(true),
        active: Set(true), created_at: Set(now), created_by: Set(None), updated_at: Set(now), updated_by: Set(None),
    }
}

/// Keeps the permission table in step with the catalog, at every start
pub async fn sync_permissions(db: &impl ConnectionTrait) -> Result<(), DbErr> {
    use entity::permission;
    use sea_orm::sea_query::OnConflict;
    use sea_orm::{ColumnTrait, QueryFilter};
    permission::Entity::insert_many(catalog::PERMISSIONS.iter().map(|p| permission::ActiveModel {
        code: Set(p.code.into()), module: Set(p.module.into()), description: Set(p.description.into()),
    }))
    .on_conflict(
        OnConflict::column(permission::Column::Code)
            .update_columns([permission::Column::Module, permission::Column::Description])
            .to_owned(),
    )
    .exec_without_returning(db)
    .await?;
    permission::Entity::delete_many()
        .filter(permission::Column::Code.is_not_in(catalog::PERMISSIONS.iter().map(|p| p.code)))
        .exec(db)
        .await?;
    Ok(())
}
