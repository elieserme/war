pub mod enums;
pub mod service_codes;

use std::collections::HashSet;
use std::sync::OnceLock;

use sqlx::PgPool;

#[derive(Debug, Clone, Copy)]
pub struct PermissionDef {
    pub code: &'static str,
    pub module: &'static str,
    pub description: &'static str,
}

#[derive(Debug, Clone, Copy)]
pub struct RoleDef {
    pub code: &'static str,
    pub name: &'static str,
    pub description: &'static str,
    pub permissions: &'static [&'static str],
}

pub const PERMISSIONS: &[PermissionDef] = &[
    PermissionDef { code: "company.read", module: "company", description: "Ver a empresa" },
    PermissionDef { code: "company.update", module: "company", description: "Editar a empresa" },
    PermissionDef { code: "settings.update", module: "company", description: "Editar as configurações" },
    PermissionDef { code: "billing.manage", module: "company", description: "Gerenciar a assinatura e os pagamentos" },
    PermissionDef { code: "support.manage", module: "company", description: "Ver e responder todos os chamados de suporte da empresa" },
    PermissionDef { code: "contract_templates.read", module: "company", description: "Ver os contratos de venda e de prestação de serviços" },
    PermissionDef { code: "contract_templates.create", module: "company", description: "Personalizar os contratos de venda e de prestação de serviços" },
    PermissionDef { code: "contract_templates.update", module: "company", description: "Editar os contratos de venda e de prestação de serviços" },
    PermissionDef { code: "contract_templates.delete", module: "company", description: "Voltar os contratos ao texto padrão" },
    PermissionDef { code: "contract_templates.trash", module: "company", description: "Ver a lixeira e restaurar os contratos" },
    PermissionDef { code: "contract_templates.audit", module: "company", description: "Ver o histórico dos contratos" },
    PermissionDef { code: "fiscal.read", module: "fiscal", description: "Ver a configuração fiscal e o certificado digital" },
    PermissionDef { code: "fiscal.manage", module: "fiscal", description: "Configurar a emissão fiscal, enviar o certificado digital e cancelar notas" },
    PermissionDef { code: "fiscal.issue", module: "fiscal", description: "Emitir notas fiscais e reenviá-las por e-mail" },
    PermissionDef { code: "users.read", module: "users", description: "Ver usuários" },
    PermissionDef { code: "users.invite", module: "users", description: "Convidar usuários" },
    PermissionDef { code: "users.update", module: "users", description: "Editar usuários" },
    PermissionDef { code: "users.audit", module: "users", description: "Ver o histórico de usuários" },
    PermissionDef { code: "roles.read", module: "users", description: "Ver perfis" },
    PermissionDef { code: "roles.create", module: "users", description: "Criar perfis" },
    PermissionDef { code: "roles.update", module: "users", description: "Editar perfis" },
    PermissionDef { code: "roles.delete", module: "users", description: "Excluir perfis" },
    PermissionDef { code: "roles.audit", module: "users", description: "Ver o histórico de perfis" },
    PermissionDef { code: "stores.read", module: "stores", description: "Ver lojas" },
    PermissionDef { code: "stores.create", module: "stores", description: "Criar lojas" },
    PermissionDef { code: "stores.update", module: "stores", description: "Editar lojas" },
    PermissionDef { code: "stores.delete", module: "stores", description: "Excluir lojas" },
    PermissionDef { code: "stores.trash", module: "stores", description: "Ver a lixeira e restaurar lojas" },
    PermissionDef { code: "stores.audit", module: "stores", description: "Ver o histórico lojas" },
    PermissionDef { code: "partners.read", module: "partners", description: "Ver parceiros" },
    PermissionDef { code: "partners.create", module: "partners", description: "Criar parceiros" },
    PermissionDef { code: "partners.update", module: "partners", description: "Editar parceiros" },
    PermissionDef { code: "partners.delete", module: "partners", description: "Excluir parceiros" },
    PermissionDef { code: "partners.trash", module: "partners", description: "Ver a lixeira e restaurar parceiros" },
    PermissionDef { code: "partners.audit", module: "partners", description: "Ver o histórico parceiros" },
    PermissionDef { code: "units.read", module: "catalog", description: "Ver unidades" },
    PermissionDef { code: "units.create", module: "catalog", description: "Criar unidades" },
    PermissionDef { code: "units.update", module: "catalog", description: "Editar unidades" },
    PermissionDef { code: "units.delete", module: "catalog", description: "Excluir unidades" },
    PermissionDef { code: "units.trash", module: "catalog", description: "Ver a lixeira e restaurar unidades" },
    PermissionDef { code: "units.audit", module: "catalog", description: "Ver o histórico unidades" },
    PermissionDef { code: "brands.read", module: "catalog", description: "Ver marcas" },
    PermissionDef { code: "brands.create", module: "catalog", description: "Criar marcas" },
    PermissionDef { code: "brands.update", module: "catalog", description: "Editar marcas" },
    PermissionDef { code: "brands.delete", module: "catalog", description: "Excluir marcas" },
    PermissionDef { code: "brands.trash", module: "catalog", description: "Ver a lixeira e restaurar marcas" },
    PermissionDef { code: "brands.audit", module: "catalog", description: "Ver o histórico marcas" },
    PermissionDef { code: "categories.read", module: "catalog", description: "Ver categorias" },
    PermissionDef { code: "categories.create", module: "catalog", description: "Criar categorias" },
    PermissionDef { code: "categories.update", module: "catalog", description: "Editar categorias" },
    PermissionDef { code: "categories.delete", module: "catalog", description: "Excluir categorias" },
    PermissionDef { code: "categories.trash", module: "catalog", description: "Ver a lixeira e restaurar categorias" },
    PermissionDef { code: "categories.audit", module: "catalog", description: "Ver o histórico categorias" },
    PermissionDef { code: "products.read", module: "catalog", description: "Ver produtos" },
    PermissionDef { code: "products.create", module: "catalog", description: "Criar produtos" },
    PermissionDef { code: "products.update", module: "catalog", description: "Editar produtos" },
    PermissionDef { code: "products.delete", module: "catalog", description: "Excluir produtos" },
    PermissionDef { code: "products.trash", module: "catalog", description: "Ver a lixeira e restaurar produtos" },
    PermissionDef { code: "products.audit", module: "catalog", description: "Ver o histórico produtos" },
    PermissionDef { code: "colors.read", module: "catalog", description: "Ver cores" },
    PermissionDef { code: "colors.create", module: "catalog", description: "Criar cores" },
    PermissionDef { code: "colors.update", module: "catalog", description: "Editar cores" },
    PermissionDef { code: "colors.delete", module: "catalog", description: "Excluir cores" },
    PermissionDef { code: "colors.trash", module: "catalog", description: "Ver a lixeira e restaurar cores" },
    PermissionDef { code: "colors.audit", module: "catalog", description: "Ver o histórico cores" },
    PermissionDef { code: "products.view_cost", module: "catalog", description: "Ver o custo dos produtos" },
    PermissionDef { code: "warehouses.read", module: "stock", description: "Ver depósitos" },
    PermissionDef { code: "warehouses.create", module: "stock", description: "Criar depósitos" },
    PermissionDef { code: "warehouses.update", module: "stock", description: "Editar depósitos" },
    PermissionDef { code: "warehouses.delete", module: "stock", description: "Excluir depósitos" },
    PermissionDef { code: "warehouses.trash", module: "stock", description: "Ver a lixeira e restaurar depósitos" },
    PermissionDef { code: "warehouses.audit", module: "stock", description: "Ver o histórico depósitos" },
    PermissionDef { code: "stock.read", module: "stock", description: "Ver o estoque" },
    PermissionDef { code: "stock.adjust", module: "stock", description: "Ajustar o estoque" },
    PermissionDef { code: "stock.transfer", module: "stock", description: "Transferir estoque" },
    PermissionDef { code: "stock.inventory", module: "stock", description: "Fazer inventário" },
    PermissionDef { code: "purchase_orders.read", module: "purchases", description: "Ver pedidos de compra" },
    PermissionDef { code: "purchase_orders.create", module: "purchases", description: "Criar pedidos de compra" },
    PermissionDef { code: "purchase_orders.update", module: "purchases", description: "Editar pedidos de compra" },
    PermissionDef { code: "purchase_orders.delete", module: "purchases", description: "Excluir pedidos de compra" },
    PermissionDef { code: "purchase_orders.trash", module: "purchases", description: "Ver a lixeira e restaurar pedidos de compra" },
    PermissionDef { code: "purchase_orders.audit", module: "purchases", description: "Ver o histórico pedidos de compra" },
    PermissionDef { code: "purchase_orders.approve", module: "purchases", description: "Aprovar pedidos de compra" },
    PermissionDef { code: "purchase_receipts.read", module: "purchases", description: "Ver recebimentos de compra" },
    PermissionDef { code: "purchase_receipts.create", module: "purchases", description: "Criar recebimentos de compra" },
    PermissionDef { code: "purchase_receipts.update", module: "purchases", description: "Editar recebimentos de compra" },
    PermissionDef { code: "purchase_receipts.delete", module: "purchases", description: "Excluir recebimentos de compra" },
    PermissionDef { code: "purchase_receipts.trash", module: "purchases", description: "Ver a lixeira e restaurar recebimentos de compra" },
    PermissionDef { code: "purchase_receipts.audit", module: "purchases", description: "Ver o histórico recebimentos de compra" },
    PermissionDef { code: "purchase_receipts.confirm", module: "purchases", description: "Confirmar recebimentos de compra" },
    PermissionDef { code: "sales.read", module: "sales", description: "Ver vendas" },
    PermissionDef { code: "sales.create", module: "sales", description: "Criar vendas" },
    PermissionDef { code: "sales.update", module: "sales", description: "Editar vendas" },
    PermissionDef { code: "sales.delete", module: "sales", description: "Excluir vendas" },
    PermissionDef { code: "sales.trash", module: "sales", description: "Ver a lixeira e restaurar vendas" },
    PermissionDef { code: "sales.audit", module: "sales", description: "Ver o histórico vendas" },
    PermissionDef { code: "sales.complete", module: "sales", description: "Concluir vendas" },
    PermissionDef { code: "sales.cancel", module: "sales", description: "Cancelar vendas" },
    PermissionDef { code: "sales.discount_override", module: "sales", description: "Dar desconto acima do limite" },
    PermissionDef { code: "sales.view_all", module: "sales", description: "Ver vendas de todos os vendedores" },
    PermissionDef { code: "sales.offline", module: "sales", description: "Vender sem conexão (desktop e celular)" },
    PermissionDef { code: "payment_methods.read", module: "sales", description: "Ver formas de pagamento" },
    PermissionDef { code: "payment_methods.create", module: "sales", description: "Criar formas de pagamento" },
    PermissionDef { code: "payment_methods.update", module: "sales", description: "Editar formas de pagamento" },
    PermissionDef { code: "payment_methods.delete", module: "sales", description: "Excluir formas de pagamento" },
    PermissionDef { code: "payment_methods.trash", module: "sales", description: "Ver a lixeira e restaurar formas de pagamento" },
    PermissionDef { code: "payment_methods.audit", module: "sales", description: "Ver o histórico formas de pagamento" },
    PermissionDef { code: "payment_terms.read", module: "sales", description: "Ver condições de pagamento" },
    PermissionDef { code: "payment_terms.create", module: "sales", description: "Criar condições de pagamento" },
    PermissionDef { code: "payment_terms.update", module: "sales", description: "Editar condições de pagamento" },
    PermissionDef { code: "payment_terms.delete", module: "sales", description: "Excluir condições de pagamento" },
    PermissionDef { code: "payment_terms.trash", module: "sales", description: "Ver a lixeira e restaurar condições de pagamento" },
    PermissionDef { code: "payment_terms.audit", module: "sales", description: "Ver o histórico condições de pagamento" },
    PermissionDef { code: "cash_sessions.open", module: "sales", description: "Abrir caixa" },
    PermissionDef { code: "cash_sessions.close", module: "sales", description: "Fechar caixa" },
    PermissionDef { code: "cash_sessions.read_all", module: "sales", description: "Ver todos os caixas" },
    PermissionDef { code: "service_orders.read", module: "service_orders", description: "Ver ordens de serviço" },
    PermissionDef { code: "service_orders.create", module: "service_orders", description: "Criar ordens de serviço" },
    PermissionDef { code: "service_orders.update", module: "service_orders", description: "Editar ordens de serviço" },
    PermissionDef { code: "service_orders.delete", module: "service_orders", description: "Excluir ordens de serviço" },
    PermissionDef { code: "service_orders.trash", module: "service_orders", description: "Ver a lixeira e restaurar ordens de serviço" },
    PermissionDef { code: "service_orders.audit", module: "service_orders", description: "Ver o histórico ordens de serviço" },
    PermissionDef { code: "service_orders.assign", module: "service_orders", description: "Atribuir ordens de serviço" },
    PermissionDef { code: "service_orders.complete", module: "service_orders", description: "Concluir ordens de serviço" },
    PermissionDef { code: "service_orders.cancel", module: "service_orders", description: "Cancelar ordens de serviço" },
    PermissionDef { code: "service_orders.view_all", module: "service_orders", description: "Ver ordens de serviço de todos os técnicos" },
    PermissionDef { code: "service_orders.offline", module: "service_orders", description: "Abrir ordens de serviço sem conexão (desktop e celular)" },
    PermissionDef { code: "service_order_questions.read", module: "service_orders", description: "Ver as perguntas do questionário de abertura da OS" },
    PermissionDef { code: "service_order_questions.create", module: "service_orders", description: "Criar perguntas do questionário de abertura da OS" },
    PermissionDef { code: "service_order_questions.update", module: "service_orders", description: "Editar perguntas do questionário de abertura da OS" },
    PermissionDef { code: "service_order_questions.delete", module: "service_orders", description: "Excluir perguntas do questionário de abertura da OS" },
    PermissionDef { code: "service_order_questions.trash", module: "service_orders", description: "Ver a lixeira e restaurar perguntas do questionário de abertura da OS" },
    PermissionDef { code: "service_order_questions.audit", module: "service_orders", description: "Ver o histórico das perguntas do questionário de abertura da OS" },
    PermissionDef { code: "financial_accounts.read", module: "finance", description: "Ver contas financeiras" },
    PermissionDef { code: "financial_accounts.create", module: "finance", description: "Criar contas financeiras" },
    PermissionDef { code: "financial_accounts.update", module: "finance", description: "Editar contas financeiras" },
    PermissionDef { code: "financial_accounts.delete", module: "finance", description: "Excluir contas financeiras" },
    PermissionDef { code: "financial_accounts.trash", module: "finance", description: "Ver a lixeira e restaurar contas financeiras" },
    PermissionDef { code: "financial_accounts.audit", module: "finance", description: "Ver o histórico contas financeiras" },
    PermissionDef { code: "financial_categories.read", module: "finance", description: "Ver categorias financeiras" },
    PermissionDef { code: "financial_categories.create", module: "finance", description: "Criar categorias financeiras" },
    PermissionDef { code: "financial_categories.update", module: "finance", description: "Editar categorias financeiras" },
    PermissionDef { code: "financial_categories.delete", module: "finance", description: "Excluir categorias financeiras" },
    PermissionDef { code: "financial_categories.trash", module: "finance", description: "Ver a lixeira e restaurar categorias financeiras" },
    PermissionDef { code: "financial_categories.audit", module: "finance", description: "Ver o histórico categorias financeiras" },
    PermissionDef { code: "cost_centers.read", module: "finance", description: "Ver centros de custo" },
    PermissionDef { code: "cost_centers.create", module: "finance", description: "Criar centros de custo" },
    PermissionDef { code: "cost_centers.update", module: "finance", description: "Editar centros de custo" },
    PermissionDef { code: "cost_centers.delete", module: "finance", description: "Excluir centros de custo" },
    PermissionDef { code: "cost_centers.trash", module: "finance", description: "Ver a lixeira e restaurar centros de custo" },
    PermissionDef { code: "cost_centers.audit", module: "finance", description: "Ver o histórico centros de custo" },
    PermissionDef { code: "financial_titles.read", module: "finance", description: "Ver títulos financeiros" },
    PermissionDef { code: "financial_titles.create", module: "finance", description: "Criar títulos financeiros" },
    PermissionDef { code: "financial_titles.update", module: "finance", description: "Editar títulos financeiros" },
    PermissionDef { code: "financial_titles.delete", module: "finance", description: "Excluir títulos financeiros" },
    PermissionDef { code: "financial_titles.trash", module: "finance", description: "Ver a lixeira e restaurar títulos financeiros" },
    PermissionDef { code: "financial_titles.audit", module: "finance", description: "Ver o histórico títulos financeiros" },
    PermissionDef { code: "financial_titles.settle", module: "finance", description: "Baixar títulos financeiros" },
    PermissionDef { code: "financial_titles.cancel", module: "finance", description: "Cancelar títulos financeiros" },
    PermissionDef { code: "financial_transactions.read", module: "finance", description: "Ver lançamentos financeiros" },
    PermissionDef { code: "financial_transactions.create", module: "finance", description: "Criar lançamentos financeiros" },
    PermissionDef { code: "financial_transactions.reverse", module: "finance", description: "Estornar lançamentos financeiros" },
    PermissionDef { code: "financial_transfers.read", module: "finance", description: "Ver transferências entre contas" },
    PermissionDef { code: "financial_transfers.create", module: "finance", description: "Criar transferências entre contas" },
    PermissionDef { code: "financial_transfers.update", module: "finance", description: "Editar transferências entre contas" },
    PermissionDef { code: "financial_transfers.delete", module: "finance", description: "Excluir transferências entre contas" },
    PermissionDef { code: "financial_transfers.trash", module: "finance", description: "Ver a lixeira e restaurar transferências entre contas" },
    PermissionDef { code: "financial_transfers.audit", module: "finance", description: "Ver o histórico transferências entre contas" },
    PermissionDef { code: "reports.sales", module: "reports", description: "Relatórios de vendas" },
    PermissionDef { code: "reports.stock", module: "reports", description: "Relatórios de estoque" },
    PermissionDef { code: "reports.financial", module: "reports", description: "Relatórios financeiros" },
    PermissionDef { code: "dashboard.read", module: "reports", description: "Ver o painel" },
    PermissionDef { code: "audit.read", module: "audit", description: "Ver a auditoria" },
];

pub const ROLES: &[RoleDef] = &[
    RoleDef {
        code: "owner",
        name: "Proprietário",
        description: "Acesso total, inclusive aos usuários e perfis. Não pode ser editado.",
        permissions: &[],
    },
    RoleDef {
        code: "admin",
        name: "Administrador",
        description: "Acesso total.",
        permissions: &[
            "company.read", "company.update", "settings.update", "support.manage",
            "fiscal.read", "fiscal.manage", "fiscal.issue",
            "users.read", "users.invite", "users.update", "users.audit",
            "roles.read", "roles.create", "roles.update", "roles.delete", "roles.audit",
            "stores.read", "stores.create", "stores.update", "stores.delete", "stores.trash", "stores.audit",
            "partners.read", "partners.create", "partners.update", "partners.delete", "partners.trash", "partners.audit",
            "units.read", "units.create", "units.update", "units.delete", "units.trash", "units.audit",
            "brands.read", "brands.create", "brands.update", "brands.delete", "brands.trash", "brands.audit",
            "categories.read", "categories.create", "categories.update", "categories.delete", "categories.trash", "categories.audit",
            "products.read", "products.create", "products.update", "products.delete", "products.trash", "products.audit",
            "colors.read", "colors.create", "colors.update", "colors.delete", "colors.trash", "colors.audit",
            "products.view_cost",
            "warehouses.read", "warehouses.create", "warehouses.update", "warehouses.delete", "warehouses.trash", "warehouses.audit",
            "stock.read", "stock.adjust", "stock.transfer", "stock.inventory",
            "purchase_orders.read", "purchase_orders.create", "purchase_orders.update", "purchase_orders.delete", "purchase_orders.trash", "purchase_orders.audit", "purchase_orders.approve",
            "purchase_receipts.read", "purchase_receipts.create", "purchase_receipts.update", "purchase_receipts.delete", "purchase_receipts.trash", "purchase_receipts.audit", "purchase_receipts.confirm",
            "sales.read", "sales.create", "sales.update", "sales.delete", "sales.trash", "sales.audit", "sales.complete", "sales.cancel", "sales.discount_override", "sales.view_all", "sales.offline",
            "payment_methods.read", "payment_methods.create", "payment_methods.update", "payment_methods.delete", "payment_methods.trash", "payment_methods.audit",
            "payment_terms.read", "payment_terms.create", "payment_terms.update", "payment_terms.delete", "payment_terms.trash", "payment_terms.audit",
            "cash_sessions.open", "cash_sessions.close", "cash_sessions.read_all",
            "service_orders.read", "service_orders.create", "service_orders.update", "service_orders.delete", "service_orders.trash", "service_orders.audit", "service_orders.assign", "service_orders.complete", "service_orders.cancel", "service_orders.view_all", "service_orders.offline",
            "service_order_questions.read", "service_order_questions.create", "service_order_questions.update", "service_order_questions.delete", "service_order_questions.trash", "service_order_questions.audit",
            "contract_templates.read", "contract_templates.create", "contract_templates.update", "contract_templates.delete", "contract_templates.trash", "contract_templates.audit",
            "financial_accounts.read", "financial_accounts.create", "financial_accounts.update", "financial_accounts.delete", "financial_accounts.trash", "financial_accounts.audit",
            "financial_categories.read", "financial_categories.create", "financial_categories.update", "financial_categories.delete", "financial_categories.trash", "financial_categories.audit",
            "cost_centers.read", "cost_centers.create", "cost_centers.update", "cost_centers.delete", "cost_centers.trash", "cost_centers.audit",
            "financial_titles.read", "financial_titles.create", "financial_titles.update", "financial_titles.delete", "financial_titles.trash", "financial_titles.audit", "financial_titles.settle", "financial_titles.cancel",
            "financial_transactions.read", "financial_transactions.create", "financial_transactions.reverse",
            "financial_transfers.read", "financial_transfers.create", "financial_transfers.update", "financial_transfers.delete", "financial_transfers.trash", "financial_transfers.audit",
            "reports.sales", "reports.stock", "reports.financial", "dashboard.read", "audit.read",
        ],
    },
    RoleDef {
        code: "manager",
        name: "Gerente",
        description: "Opera a empresa toda; vê usuários e perfis sem editar.",
        permissions: &[
            "company.read", "fiscal.read", "fiscal.issue", "users.read", "roles.read",
            "stores.read", "stores.create", "stores.update", "stores.delete", "stores.trash", "stores.audit",
            "partners.read", "partners.create", "partners.update", "partners.delete", "partners.trash", "partners.audit",
            "units.read", "units.create", "units.update", "units.delete", "units.trash", "units.audit",
            "brands.read", "brands.create", "brands.update", "brands.delete", "brands.trash", "brands.audit",
            "categories.read", "categories.create", "categories.update", "categories.delete", "categories.trash", "categories.audit",
            "products.read", "products.create", "products.update", "products.delete", "products.trash", "products.audit",
            "colors.read", "colors.create", "colors.update", "colors.delete", "colors.trash", "colors.audit",
            "products.view_cost",
            "warehouses.read", "warehouses.create", "warehouses.update", "warehouses.delete", "warehouses.trash", "warehouses.audit",
            "stock.read", "stock.adjust", "stock.transfer", "stock.inventory",
            "purchase_orders.read", "purchase_orders.create", "purchase_orders.update", "purchase_orders.delete", "purchase_orders.trash", "purchase_orders.audit", "purchase_orders.approve",
            "purchase_receipts.read", "purchase_receipts.create", "purchase_receipts.update", "purchase_receipts.delete", "purchase_receipts.trash", "purchase_receipts.audit", "purchase_receipts.confirm",
            "sales.read", "sales.create", "sales.update", "sales.delete", "sales.trash", "sales.audit", "sales.complete", "sales.cancel", "sales.discount_override", "sales.view_all", "sales.offline",
            "payment_methods.read", "payment_methods.create", "payment_methods.update", "payment_methods.delete", "payment_methods.trash", "payment_methods.audit",
            "payment_terms.read", "payment_terms.create", "payment_terms.update", "payment_terms.delete", "payment_terms.trash", "payment_terms.audit",
            "cash_sessions.open", "cash_sessions.close", "cash_sessions.read_all",
            "service_orders.read", "service_orders.create", "service_orders.update", "service_orders.delete", "service_orders.trash", "service_orders.audit", "service_orders.assign", "service_orders.complete", "service_orders.cancel", "service_orders.view_all", "service_orders.offline",
            "service_order_questions.read", "service_order_questions.create", "service_order_questions.update", "service_order_questions.delete", "service_order_questions.trash", "service_order_questions.audit",
            "contract_templates.read", "contract_templates.create", "contract_templates.update", "contract_templates.delete", "contract_templates.trash", "contract_templates.audit",
            "financial_accounts.read", "financial_accounts.create", "financial_accounts.update", "financial_accounts.delete", "financial_accounts.trash", "financial_accounts.audit",
            "financial_categories.read", "financial_categories.create", "financial_categories.update", "financial_categories.delete", "financial_categories.trash", "financial_categories.audit",
            "cost_centers.read", "cost_centers.create", "cost_centers.update", "cost_centers.delete", "cost_centers.trash", "cost_centers.audit",
            "financial_titles.read", "financial_titles.create", "financial_titles.update", "financial_titles.delete", "financial_titles.trash", "financial_titles.audit", "financial_titles.settle", "financial_titles.cancel",
            "financial_transactions.read", "financial_transactions.create", "financial_transactions.reverse",
            "financial_transfers.read", "financial_transfers.create", "financial_transfers.update", "financial_transfers.delete", "financial_transfers.trash", "financial_transfers.audit",
            "reports.sales", "reports.stock", "reports.financial", "dashboard.read", "audit.read",
        ],
    },
    RoleDef {
        code: "seller",
        name: "Vendedor",
        description: "Vende, abre caixa e ordens de serviço; vê só as próprias.",
        permissions: &[
            "stores.read", "warehouses.read", "units.read", "brands.read", "categories.read",
            "products.read", "colors.read", "payment_methods.read", "payment_terms.read",
            "partners.read", "partners.create", "partners.update", "stock.read",
            "sales.read", "sales.create", "sales.update", "sales.complete", "sales.offline",
            "cash_sessions.open", "cash_sessions.close",
            "service_orders.read", "service_orders.create", "service_orders.offline",
            "service_order_questions.read", "reports.sales", "dashboard.read",
        ],
    },
    RoleDef {
        code: "technician",
        name: "Técnico",
        description: "Atende as ordens de serviço atribuídas a ele.",
        permissions: &[
            "stores.read", "warehouses.read", "units.read", "brands.read", "categories.read",
            "products.read", "colors.read", "partners.read", "partners.create", "partners.update",
            "stock.read", "service_orders.read", "service_orders.update", "service_orders.complete",
            "service_order_questions.read", "dashboard.read",
        ],
    },
    RoleDef {
        code: "stock_keeper",
        name: "Estoquista",
        description: "Cuida do catálogo, do estoque e dos recebimentos de compra.",
        permissions: &[
            "stores.read", "warehouses.read", "warehouses.create", "warehouses.update", "warehouses.delete",
            "units.read", "units.create", "units.update", "units.delete",
            "brands.read", "brands.create", "brands.update", "brands.delete",
            "categories.read", "categories.create", "categories.update", "categories.delete",
            "products.read", "products.create", "products.update", "products.delete",
            "colors.read", "colors.create", "colors.update", "colors.delete",
            "partners.read", "products.view_cost",
            "stock.read", "stock.adjust", "stock.transfer", "stock.inventory",
            "purchase_orders.read", "purchase_orders.create",
            "purchase_receipts.read", "purchase_receipts.create", "purchase_receipts.confirm",
            "reports.stock", "dashboard.read",
        ],
    },
    RoleDef {
        code: "finance",
        name: "Financeiro",
        description: "Cuida do financeiro e vê as vendas e compras.",
        permissions: &[
            "stores.read", "warehouses.read", "units.read", "brands.read", "categories.read",
            "products.read", "colors.read", "partners.read", "partners.create", "partners.update", "partners.delete",
            "products.view_cost", "stock.read", "purchase_orders.read", "purchase_receipts.read",
            "sales.read", "service_orders.read", "reports.financial", "dashboard.read",
            "financial_accounts.read", "financial_accounts.create", "financial_accounts.update", "financial_accounts.delete",
            "financial_categories.read", "financial_categories.create", "financial_categories.update", "financial_categories.delete",
            "cost_centers.read", "cost_centers.create", "cost_centers.update", "cost_centers.delete",
            "financial_titles.read", "financial_titles.create", "financial_titles.update", "financial_titles.delete",
            "financial_transfers.read", "financial_transfers.create", "financial_transfers.update", "financial_transfers.delete",
            "financial_titles.settle", "financial_titles.cancel",
            "financial_transactions.read", "financial_transactions.create", "financial_transactions.reverse",
        ],
    },
];

pub fn is_known_permission(code: &str) -> bool {
    static KNOWN: OnceLock<HashSet<&'static str>> = OnceLock::new();
    KNOWN
        .get_or_init(|| PERMISSIONS.iter().map(|p| p.code).collect())
        .contains(code)
}

/// Synchronizes `public.permission` with the code catalog on startup.
pub async fn sync_permissions(pool: &PgPool) -> Result<(), sqlx::Error> {
    let mut tx = pool.begin().await?;
    let codes: Vec<&str> = PERMISSIONS.iter().map(|p| p.code).collect();
    for perm in PERMISSIONS {
        sqlx::query(
            r#"
            INSERT INTO public.permission (code, module, description)
            VALUES ($1, $2, $3)
            ON CONFLICT (code) DO UPDATE
            SET module = EXCLUDED.module, description = EXCLUDED.description
            "#,
        )
        .bind(perm.code)
        .bind(perm.module)
        .bind(perm.description)
        .execute(&mut *tx)
        .await?;
    }
    sqlx::query("DELETE FROM public.permission WHERE NOT (code = ANY($1))")
        .bind(&codes)
        .execute(&mut *tx)
        .await?;
    tx.commit().await?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn every_role_permission_is_known() {
        for role in ROLES {
            for &perm in role.permissions {
                assert!(
                    is_known_permission(perm),
                    "role {} references unknown permission {}",
                    role.code,
                    perm
                );
            }
        }
    }
}
