using Decisao.Api.Core;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Decisao.Api.Migrations
{
    /// <inheritdoc />
    public partial class TenantSecurity : Migration
    {
        // The catalog of permissions (04 §2.1), global and read only
        private const string Permissions = """
            insert into permission (code, module, description) values
                ('company.read', 'company', 'Ver a empresa'),
                ('company.update', 'company', 'Editar a empresa'),
                ('settings.update', 'company', 'Editar as configurações'),
                ('users.read', 'users', 'Ver usuários'),
                ('users.invite', 'users', 'Convidar usuários'),
                ('users.update', 'users', 'Editar usuários'),
                ('users.delete', 'users', 'Remover usuários'),
                ('users.audit', 'users', 'Ver o histórico de usuários'),
                ('roles.read', 'users', 'Ver perfis'),
                ('roles.create', 'users', 'Criar perfis'),
                ('roles.update', 'users', 'Editar perfis'),
                ('roles.delete', 'users', 'Excluir perfis'),
                ('roles.audit', 'users', 'Ver o histórico de perfis'),
                ('stores.read', 'stores', 'Ver lojas'),
                ('stores.create', 'stores', 'Criar lojas'),
                ('stores.update', 'stores', 'Editar lojas'),
                ('stores.delete', 'stores', 'Excluir lojas'),
                ('stores.trash', 'stores', 'Ver a lixeira e restaurar lojas'),
                ('stores.audit', 'stores', 'Ver o histórico lojas'),
                ('partners.read', 'partners', 'Ver parceiros'),
                ('partners.create', 'partners', 'Criar parceiros'),
                ('partners.update', 'partners', 'Editar parceiros'),
                ('partners.delete', 'partners', 'Excluir parceiros'),
                ('partners.trash', 'partners', 'Ver a lixeira e restaurar parceiros'),
                ('partners.audit', 'partners', 'Ver o histórico parceiros'),
                ('units.read', 'catalog', 'Ver unidades'),
                ('units.create', 'catalog', 'Criar unidades'),
                ('units.update', 'catalog', 'Editar unidades'),
                ('units.delete', 'catalog', 'Excluir unidades'),
                ('units.trash', 'catalog', 'Ver a lixeira e restaurar unidades'),
                ('units.audit', 'catalog', 'Ver o histórico unidades'),
                ('brands.read', 'catalog', 'Ver marcas'),
                ('brands.create', 'catalog', 'Criar marcas'),
                ('brands.update', 'catalog', 'Editar marcas'),
                ('brands.delete', 'catalog', 'Excluir marcas'),
                ('brands.trash', 'catalog', 'Ver a lixeira e restaurar marcas'),
                ('brands.audit', 'catalog', 'Ver o histórico marcas'),
                ('categories.read', 'catalog', 'Ver categorias'),
                ('categories.create', 'catalog', 'Criar categorias'),
                ('categories.update', 'catalog', 'Editar categorias'),
                ('categories.delete', 'catalog', 'Excluir categorias'),
                ('categories.trash', 'catalog', 'Ver a lixeira e restaurar categorias'),
                ('categories.audit', 'catalog', 'Ver o histórico categorias'),
                ('products.read', 'catalog', 'Ver produtos'),
                ('products.create', 'catalog', 'Criar produtos'),
                ('products.update', 'catalog', 'Editar produtos'),
                ('products.delete', 'catalog', 'Excluir produtos'),
                ('products.trash', 'catalog', 'Ver a lixeira e restaurar produtos'),
                ('products.audit', 'catalog', 'Ver o histórico produtos'),
                ('colors.read', 'catalog', 'Ver cores'),
                ('colors.create', 'catalog', 'Criar cores'),
                ('colors.update', 'catalog', 'Editar cores'),
                ('colors.delete', 'catalog', 'Excluir cores'),
                ('colors.trash', 'catalog', 'Ver a lixeira e restaurar cores'),
                ('colors.audit', 'catalog', 'Ver o histórico cores'),
                ('products.view_cost', 'catalog', 'Ver o custo dos produtos'),
                ('warehouses.read', 'stock', 'Ver depósitos'),
                ('warehouses.create', 'stock', 'Criar depósitos'),
                ('warehouses.update', 'stock', 'Editar depósitos'),
                ('warehouses.delete', 'stock', 'Excluir depósitos'),
                ('warehouses.trash', 'stock', 'Ver a lixeira e restaurar depósitos'),
                ('warehouses.audit', 'stock', 'Ver o histórico depósitos'),
                ('stock.read', 'stock', 'Ver o estoque'),
                ('stock.adjust', 'stock', 'Ajustar o estoque'),
                ('stock.transfer', 'stock', 'Transferir estoque'),
                ('stock.inventory', 'stock', 'Fazer inventário'),
                ('purchase_orders.read', 'purchases', 'Ver pedidos de compra'),
                ('purchase_orders.create', 'purchases', 'Criar pedidos de compra'),
                ('purchase_orders.update', 'purchases', 'Editar pedidos de compra'),
                ('purchase_orders.delete', 'purchases', 'Excluir pedidos de compra'),
                ('purchase_orders.trash', 'purchases', 'Ver a lixeira e restaurar pedidos de compra'),
                ('purchase_orders.audit', 'purchases', 'Ver o histórico pedidos de compra'),
                ('purchase_orders.approve', 'purchases', 'Aprovar pedidos de compra'),
                ('purchase_receipts.read', 'purchases', 'Ver recebimentos de compra'),
                ('purchase_receipts.create', 'purchases', 'Criar recebimentos de compra'),
                ('purchase_receipts.update', 'purchases', 'Editar recebimentos de compra'),
                ('purchase_receipts.delete', 'purchases', 'Excluir recebimentos de compra'),
                ('purchase_receipts.trash', 'purchases', 'Ver a lixeira e restaurar recebimentos de compra'),
                ('purchase_receipts.audit', 'purchases', 'Ver o histórico recebimentos de compra'),
                ('purchase_receipts.confirm', 'purchases', 'Confirmar recebimentos de compra'),
                ('sales.read', 'sales', 'Ver vendas'),
                ('sales.create', 'sales', 'Criar vendas'),
                ('sales.update', 'sales', 'Editar vendas'),
                ('sales.delete', 'sales', 'Excluir vendas'),
                ('sales.trash', 'sales', 'Ver a lixeira e restaurar vendas'),
                ('sales.audit', 'sales', 'Ver o histórico vendas'),
                ('sales.complete', 'sales', 'Concluir vendas'),
                ('sales.cancel', 'sales', 'Cancelar vendas'),
                ('sales.discount_override', 'sales', 'Dar desconto acima do limite'),
                ('sales.view_all', 'sales', 'Ver vendas de todos os vendedores'),
                ('payment_methods.read', 'sales', 'Ver formas de pagamento'),
                ('payment_methods.create', 'sales', 'Criar formas de pagamento'),
                ('payment_methods.update', 'sales', 'Editar formas de pagamento'),
                ('payment_methods.delete', 'sales', 'Excluir formas de pagamento'),
                ('payment_methods.trash', 'sales', 'Ver a lixeira e restaurar formas de pagamento'),
                ('payment_methods.audit', 'sales', 'Ver o histórico formas de pagamento'),
                ('payment_terms.read', 'sales', 'Ver condições de pagamento'),
                ('payment_terms.create', 'sales', 'Criar condições de pagamento'),
                ('payment_terms.update', 'sales', 'Editar condições de pagamento'),
                ('payment_terms.delete', 'sales', 'Excluir condições de pagamento'),
                ('payment_terms.trash', 'sales', 'Ver a lixeira e restaurar condições de pagamento'),
                ('payment_terms.audit', 'sales', 'Ver o histórico condições de pagamento'),
                ('cash_sessions.open', 'sales', 'Abrir caixa'),
                ('cash_sessions.close', 'sales', 'Fechar caixa'),
                ('cash_sessions.read_all', 'sales', 'Ver todos os caixas'),
                ('service_orders.read', 'service_orders', 'Ver ordens de serviço'),
                ('service_orders.create', 'service_orders', 'Criar ordens de serviço'),
                ('service_orders.update', 'service_orders', 'Editar ordens de serviço'),
                ('service_orders.delete', 'service_orders', 'Excluir ordens de serviço'),
                ('service_orders.trash', 'service_orders', 'Ver a lixeira e restaurar ordens de serviço'),
                ('service_orders.audit', 'service_orders', 'Ver o histórico ordens de serviço'),
                ('service_orders.assign', 'service_orders', 'Atribuir ordens de serviço'),
                ('service_orders.complete', 'service_orders', 'Concluir ordens de serviço'),
                ('service_orders.cancel', 'service_orders', 'Cancelar ordens de serviço'),
                ('service_orders.view_all', 'service_orders', 'Ver ordens de serviço de todos os técnicos'),
                ('financial_accounts.read', 'finance', 'Ver contas financeiras'),
                ('financial_accounts.create', 'finance', 'Criar contas financeiras'),
                ('financial_accounts.update', 'finance', 'Editar contas financeiras'),
                ('financial_accounts.delete', 'finance', 'Excluir contas financeiras'),
                ('financial_accounts.trash', 'finance', 'Ver a lixeira e restaurar contas financeiras'),
                ('financial_accounts.audit', 'finance', 'Ver o histórico contas financeiras'),
                ('financial_categories.read', 'finance', 'Ver categorias financeiras'),
                ('financial_categories.create', 'finance', 'Criar categorias financeiras'),
                ('financial_categories.update', 'finance', 'Editar categorias financeiras'),
                ('financial_categories.delete', 'finance', 'Excluir categorias financeiras'),
                ('financial_categories.trash', 'finance', 'Ver a lixeira e restaurar categorias financeiras'),
                ('financial_categories.audit', 'finance', 'Ver o histórico categorias financeiras'),
                ('cost_centers.read', 'finance', 'Ver centros de custo'),
                ('cost_centers.create', 'finance', 'Criar centros de custo'),
                ('cost_centers.update', 'finance', 'Editar centros de custo'),
                ('cost_centers.delete', 'finance', 'Excluir centros de custo'),
                ('cost_centers.trash', 'finance', 'Ver a lixeira e restaurar centros de custo'),
                ('cost_centers.audit', 'finance', 'Ver o histórico centros de custo'),
                ('financial_titles.read', 'finance', 'Ver títulos financeiros'),
                ('financial_titles.create', 'finance', 'Criar títulos financeiros'),
                ('financial_titles.update', 'finance', 'Editar títulos financeiros'),
                ('financial_titles.delete', 'finance', 'Excluir títulos financeiros'),
                ('financial_titles.trash', 'finance', 'Ver a lixeira e restaurar títulos financeiros'),
                ('financial_titles.audit', 'finance', 'Ver o histórico títulos financeiros'),
                ('financial_titles.settle', 'finance', 'Baixar títulos financeiros'),
                ('financial_titles.cancel', 'finance', 'Cancelar títulos financeiros'),
                ('financial_transactions.read', 'finance', 'Ver lançamentos financeiros'),
                ('financial_transactions.create', 'finance', 'Criar lançamentos financeiros'),
                ('financial_transactions.reverse', 'finance', 'Estornar lançamentos financeiros'),
                ('financial_transfers.read', 'finance', 'Ver transferências entre contas'),
                ('financial_transfers.create', 'finance', 'Criar transferências entre contas'),
                ('financial_transfers.update', 'finance', 'Editar transferências entre contas'),
                ('financial_transfers.delete', 'finance', 'Excluir transferências entre contas'),
                ('financial_transfers.trash', 'finance', 'Ver a lixeira e restaurar transferências entre contas'),
                ('financial_transfers.audit', 'finance', 'Ver o histórico transferências entre contas'),
                ('reports.sales', 'reports', 'Relatórios de vendas'),
                ('reports.stock', 'reports', 'Relatórios de estoque'),
                ('reports.financial', 'reports', 'Relatórios financeiros'),
                ('dashboard.read', 'reports', 'Ver o painel'),
                ('audit.read', 'audit', 'Ver a auditoria')
            on conflict (code) do update set module = excluded.module, description = excluded.description;
            """;

        // Every table of a company under row level security (one database, tenant_id per row)
        internal static readonly string[] TenantTables =
        [
            "brand", "color", "cost_center", "document_sequence", "financial_category", "payment_term", "product_category",
            "role", "store", "unit", "brand_model", "partner", "financial_account", "membership", "warehouse", "product",
            "financial_title", "partner_address", "partner_contact", "cash_session", "financial_transfer", "payment_method",
            "membership_role", "membership_store", "inventory_count", "purchase_order", "stock_transfer", "product_image",
            "stock_balance", "stock_movement", "sales_order", "financial_installment", "inventory_count_item",
            "purchase_order_item", "purchase_receipt", "stock_transfer_item", "sales_order_item", "sales_order_payment",
            "service_order", "financial_transaction", "purchase_receipt_item", "service_order_equipment",
            "service_order_item", "service_order_status_history",
        ];

        // The history: rows of the global records (users) have no company
        internal static readonly string[] NullableTenantTables = ["audit_revision", "audit_record"];

        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            foreach (var table in TenantTables)
            {
                migrationBuilder.Sql(Rls.Enable(table));
            }
            foreach (var table in NullableTenantTables)
            {
                migrationBuilder.Sql(Rls.Enable(table, nullableTenant: true));
            }
            migrationBuilder.Sql(Permissions);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("delete from permission;");
            foreach (var table in TenantTables.Concat(NullableTenantTables))
            {
                migrationBuilder.Sql(Rls.Disable(table));
            }
        }
    }
}
