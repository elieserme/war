using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Logging;
using Npgsql;

namespace Decisao.Core.Api.Features.Auth;

public sealed record PermissionEntry(string Code, string Module, string Description);
public sealed record SystemRoleEntry(string Code, string Name, string Description, string[] Permissions);

/// <summary>
/// Exact port of api/internal/auth/catalog/catalog.go.
/// </summary>
public static class PermissionCatalog
{
    public const string OwnerRole = "owner";

    public static readonly PermissionEntry[] Permissions =
    [
        new("company.read", "company", "Ver a empresa"),
        new("company.update", "company", "Editar a empresa"),
        new("settings.update", "company", "Editar as configurações"),
        new("billing.manage", "company", "Gerenciar a assinatura e os pagamentos"),
        new("support.manage", "company", "Ver e responder todos os chamados de suporte da empresa"),
        new("contract_templates.read", "company", "Ver os contratos de venda e de prestação de serviços"),
        new("contract_templates.create", "company", "Personalizar os contratos de venda e de prestação de serviços"),
        new("contract_templates.update", "company", "Editar os contratos de venda e de prestação de serviços"),
        new("contract_templates.delete", "company", "Voltar os contratos ao texto padrão"),
        new("contract_templates.trash", "company", "Ver a lixeira e restaurar os contratos"),
        new("contract_templates.audit", "company", "Ver o histórico dos contratos"),
        new("fiscal.read", "fiscal", "Ver a configuração fiscal e o certificado digital"),
        new("fiscal.manage", "fiscal", "Configurar a emissão fiscal, enviar o certificado digital e cancelar notas"),
        new("fiscal.issue", "fiscal", "Emitir notas fiscais e reenviá-las por e-mail"),
        new("users.read", "users", "Ver usuários"),
        new("users.invite", "users", "Convidar usuários"),
        new("users.update", "users", "Editar usuários"),
        new("users.audit", "users", "Ver o histórico de usuários"),
        new("roles.read", "users", "Ver perfis"),
        new("roles.create", "users", "Criar perfis"),
        new("roles.update", "users", "Editar perfis"),
        new("roles.delete", "users", "Excluir perfis"),
        new("roles.audit", "users", "Ver o histórico de perfis"),
        new("stores.read", "stores", "Ver lojas"),
        new("stores.create", "stores", "Criar lojas"),
        new("stores.update", "stores", "Editar lojas"),
        new("stores.delete", "stores", "Excluir lojas"),
        new("stores.trash", "stores", "Ver a lixeira e restaurar lojas"),
        new("stores.audit", "stores", "Ver o histórico lojas"),
        new("partners.read", "partners", "Ver parceiros"),
        new("partners.create", "partners", "Criar parceiros"),
        new("partners.update", "partners", "Editar parceiros"),
        new("partners.delete", "partners", "Excluir parceiros"),
        new("partners.trash", "partners", "Ver a lixeira e restaurar parceiros"),
        new("partners.audit", "partners", "Ver o histórico parceiros"),
        new("units.read", "catalog", "Ver unidades"),
        new("units.create", "catalog", "Criar unidades"),
        new("units.update", "catalog", "Editar unidades"),
        new("units.delete", "catalog", "Excluir unidades"),
        new("units.trash", "catalog", "Ver a lixeira e restaurar unidades"),
        new("units.audit", "catalog", "Ver o histórico unidades"),
        new("brands.read", "catalog", "Ver marcas"),
        new("brands.create", "catalog", "Criar marcas"),
        new("brands.update", "catalog", "Editar marcas"),
        new("brands.delete", "catalog", "Excluir marcas"),
        new("brands.trash", "catalog", "Ver a lixeira e restaurar marcas"),
        new("brands.audit", "catalog", "Ver o histórico marcas"),
        new("categories.read", "catalog", "Ver categorias"),
        new("categories.create", "catalog", "Criar categorias"),
        new("categories.update", "catalog", "Editar categorias"),
        new("categories.delete", "catalog", "Excluir categorias"),
        new("categories.trash", "catalog", "Ver a lixeira e restaurar categorias"),
        new("categories.audit", "catalog", "Ver o histórico categorias"),
        new("products.read", "catalog", "Ver produtos"),
        new("products.create", "catalog", "Criar produtos"),
        new("products.update", "catalog", "Editar produtos"),
        new("products.delete", "catalog", "Excluir produtos"),
        new("products.trash", "catalog", "Ver a lixeira e restaurar produtos"),
        new("products.audit", "catalog", "Ver o histórico produtos"),
        new("colors.read", "catalog", "Ver cores"),
        new("colors.create", "catalog", "Criar cores"),
        new("colors.update", "catalog", "Editar cores"),
        new("colors.delete", "catalog", "Excluir cores"),
        new("colors.trash", "catalog", "Ver a lixeira e restaurar cores"),
        new("colors.audit", "catalog", "Ver o histórico cores"),
        new("products.view_cost", "catalog", "Ver o custo dos produtos"),
        new("warehouses.read", "stock", "Ver depósitos"),
        new("warehouses.create", "stock", "Criar depósitos"),
        new("warehouses.update", "stock", "Editar depósitos"),
        new("warehouses.delete", "stock", "Excluir depósitos"),
        new("warehouses.trash", "stock", "Ver a lixeira e restaurar depósitos"),
        new("warehouses.audit", "stock", "Ver o histórico depósitos"),
        new("stock.read", "stock", "Ver o estoque"),
        new("stock.adjust", "stock", "Ajustar o estoque"),
        new("stock.transfer", "stock", "Transferir estoque"),
        new("stock.inventory", "stock", "Fazer inventário"),
        new("purchase_orders.read", "purchases", "Ver pedidos de compra"),
        new("purchase_orders.create", "purchases", "Criar pedidos de compra"),
        new("purchase_orders.update", "purchases", "Editar pedidos de compra"),
        new("purchase_orders.delete", "purchases", "Excluir pedidos de compra"),
        new("purchase_orders.trash", "purchases", "Ver a lixeira e restaurar pedidos de compra"),
        new("purchase_orders.audit", "purchases", "Ver o histórico pedidos de compra"),
        new("purchase_orders.approve", "purchases", "Aprovar pedidos de compra"),
        new("purchase_receipts.read", "purchases", "Ver recebimentos de compra"),
        new("purchase_receipts.create", "purchases", "Criar recebimentos de compra"),
        new("purchase_receipts.update", "purchases", "Editar recebimentos de compra"),
        new("purchase_receipts.delete", "purchases", "Excluir recebimentos de compra"),
        new("purchase_receipts.trash", "purchases", "Ver a lixeira e restaurar recebimentos de compra"),
        new("purchase_receipts.audit", "purchases", "Ver o histórico recebimentos de compra"),
        new("purchase_receipts.confirm", "purchases", "Confirmar recebimentos de compra"),
        new("sales.read", "sales", "Ver vendas"),
        new("sales.create", "sales", "Criar vendas"),
        new("sales.update", "sales", "Editar vendas"),
        new("sales.delete", "sales", "Excluir vendas"),
        new("sales.trash", "sales", "Ver a lixeira e restaurar vendas"),
        new("sales.audit", "sales", "Ver o histórico vendas"),
        new("sales.complete", "sales", "Concluir vendas"),
        new("sales.cancel", "sales", "Cancelar vendas"),
        new("sales.discount_override", "sales", "Dar desconto acima do limite"),
        new("sales.view_all", "sales", "Ver vendas de todos os vendedores"),
        new("sales.offline", "sales", "Vender sem conexão (desktop e celular)"),
        new("payment_methods.read", "sales", "Ver formas de pagamento"),
        new("payment_methods.create", "sales", "Criar formas de pagamento"),
        new("payment_methods.update", "sales", "Editar formas de pagamento"),
        new("payment_methods.delete", "sales", "Excluir formas de pagamento"),
        new("payment_methods.trash", "sales", "Ver a lixeira e restaurar formas de pagamento"),
        new("payment_methods.audit", "sales", "Ver o histórico formas de pagamento"),
        new("payment_terms.read", "sales", "Ver condições de pagamento"),
        new("payment_terms.create", "sales", "Criar condições de pagamento"),
        new("payment_terms.update", "sales", "Editar condições de pagamento"),
        new("payment_terms.delete", "sales", "Excluir condições de pagamento"),
        new("payment_terms.trash", "sales", "Ver a lixeira e restaurar condições de pagamento"),
        new("payment_terms.audit", "sales", "Ver o histórico condições de pagamento"),
        new("cash_sessions.open", "sales", "Abrir caixa"),
        new("cash_sessions.close", "sales", "Fechar caixa"),
        new("cash_sessions.read_all", "sales", "Ver todos os caixas"),
        new("service_orders.read", "service_orders", "Ver ordens de serviço"),
        new("service_orders.create", "service_orders", "Criar ordens de serviço"),
        new("service_orders.update", "service_orders", "Editar ordens de serviço"),
        new("service_orders.delete", "service_orders", "Excluir ordens de serviço"),
        new("service_orders.trash", "service_orders", "Ver a lixeira e restaurar ordens de serviço"),
        new("service_orders.audit", "service_orders", "Ver o histórico ordens de serviço"),
        new("service_orders.assign", "service_orders", "Atribuir ordens de serviço"),
        new("service_orders.complete", "service_orders", "Concluir ordens de serviço"),
        new("service_orders.cancel", "service_orders", "Cancelar ordens de serviço"),
        new("service_orders.view_all", "service_orders", "Ver ordens de serviço de todos os técnicos"),
        new("service_orders.offline", "service_orders", "Abrir ordens de serviço sem conexão (desktop e celular)"),
        new("service_order_questions.read", "service_orders", "Ver as perguntas do questionário de abertura da OS"),
        new("service_order_questions.create", "service_orders", "Criar perguntas do questionário de abertura da OS"),
        new("service_order_questions.update", "service_orders", "Editar perguntas do questionário de abertura da OS"),
        new("service_order_questions.delete", "service_orders", "Excluir perguntas do questionário de abertura da OS"),
        new("service_order_questions.trash", "service_orders", "Ver a lixeira e restaurar perguntas do questionário de abertura da OS"),
        new("service_order_questions.audit", "service_orders", "Ver o histórico das perguntas do questionário de abertura da OS"),
        new("financial_accounts.read", "finance", "Ver contas financeiras"),
        new("financial_accounts.create", "finance", "Criar contas financeiras"),
        new("financial_accounts.update", "finance", "Editar contas financeiras"),
        new("financial_accounts.delete", "finance", "Excluir contas financeiras"),
        new("financial_accounts.trash", "finance", "Ver a lixeira e restaurar contas financeiras"),
        new("financial_accounts.audit", "finance", "Ver o histórico contas financeiras"),
        new("financial_categories.read", "finance", "Ver categorias financeiras"),
        new("financial_categories.create", "finance", "Criar categorias financeiras"),
        new("financial_categories.update", "finance", "Editar categorias financeiras"),
        new("financial_categories.delete", "finance", "Excluir categorias financeiras"),
        new("financial_categories.trash", "finance", "Ver a lixeira e restaurar categorias financeiras"),
        new("financial_categories.audit", "finance", "Ver o histórico categorias financeiras"),
        new("cost_centers.read", "finance", "Ver centros de custo"),
        new("cost_centers.create", "finance", "Criar centros de custo"),
        new("cost_centers.update", "finance", "Editar centros de custo"),
        new("cost_centers.delete", "finance", "Excluir centros de custo"),
        new("cost_centers.trash", "finance", "Ver a lixeira e restaurar centros de custo"),
        new("cost_centers.audit", "finance", "Ver o histórico centros de custo"),
        new("financial_titles.read", "finance", "Ver títulos financeiros"),
        new("financial_titles.create", "finance", "Criar títulos financeiros"),
        new("financial_titles.update", "finance", "Editar títulos financeiros"),
        new("financial_titles.delete", "finance", "Excluir títulos financeiros"),
        new("financial_titles.trash", "finance", "Ver a lixeira e restaurar títulos financeiros"),
        new("financial_titles.audit", "finance", "Ver o histórico títulos financeiros"),
        new("financial_titles.settle", "finance", "Baixar títulos financeiros"),
        new("financial_titles.cancel", "finance", "Cancelar títulos financeiros"),
        new("financial_transactions.read", "finance", "Ver lançamentos financeiros"),
        new("financial_transactions.create", "finance", "Criar lançamentos financeiros"),
        new("financial_transactions.reverse", "finance", "Estornar lançamentos financeiros"),
        new("financial_transfers.read", "finance", "Ver transferências entre contas"),
        new("financial_transfers.create", "finance", "Criar transferências entre contas"),
        new("financial_transfers.update", "finance", "Editar transferências entre contas"),
        new("financial_transfers.delete", "finance", "Excluir transferências entre contas"),
        new("financial_transfers.trash", "finance", "Ver a lixeira e restaurar transferências entre contas"),
        new("financial_transfers.audit", "finance", "Ver o histórico transferências entre contas"),
        new("reports.sales", "reports", "Relatórios de vendas"),
        new("reports.stock", "reports", "Relatórios de estoque"),
        new("reports.financial", "reports", "Relatórios financeiros"),
        new("dashboard.read", "reports", "Ver o painel"),
        new("audit.read", "audit", "Ver a auditoria"),
    ];

    private static readonly string[] AdminPermissions = Permissions
        .Select(p => p.Code)
        .Where(c => c != "billing.manage")
        .ToArray();

    private static readonly string[] ManagerPermissions = AdminPermissions
        .Where(c => c is not ("company.update" or "settings.update" or "support.manage" or "fiscal.manage"
            or "users.invite" or "users.update" or "users.audit"
            or "roles.create" or "roles.update" or "roles.delete" or "roles.audit"))
        .ToArray();

    public static readonly SystemRoleEntry[] SystemRoles =
    [
        new("owner", "Proprietário", "Acesso total, inclusive aos usuários e perfis. Não pode ser editado.", []),
        new("admin", "Administrador", "Acesso total.", AdminPermissions),
        new("manager", "Gerente", "Opera a empresa toda; vê usuários e perfis sem editar.", ManagerPermissions),
        new("seller", "Vendedor", "Vende, abre caixa e ordens de serviço; vê só as próprias.",
            ["stores.read", "warehouses.read", "units.read", "brands.read", "categories.read", "products.read", "colors.read",
             "payment_methods.read", "payment_terms.read", "partners.read", "partners.create", "partners.update", "stock.read",
             "sales.read", "sales.create", "sales.update", "sales.complete", "sales.offline", "cash_sessions.open", "cash_sessions.close",
             "service_orders.read", "service_orders.create", "service_orders.offline", "service_order_questions.read", "reports.sales", "dashboard.read"]),
        new("technician", "Técnico", "Atende as ordens de serviço atribuídas a ele.",
            ["stores.read", "warehouses.read", "units.read", "brands.read", "categories.read", "products.read", "colors.read",
             "partners.read", "partners.create", "partners.update", "stock.read", "service_orders.read", "service_orders.update",
             "service_orders.complete", "service_order_questions.read", "dashboard.read"]),
        new("stock_keeper", "Estoquista", "Cuida do catálogo, do estoque e dos recebimentos de compra.",
            ["stores.read", "warehouses.read", "warehouses.create", "warehouses.update", "warehouses.delete",
             "units.read", "units.create", "units.update", "units.delete", "brands.read", "brands.create", "brands.update", "brands.delete",
             "categories.read", "categories.create", "categories.update", "categories.delete", "products.read", "products.create", "products.update", "products.delete",
             "colors.read", "colors.create", "colors.update", "colors.delete", "partners.read", "products.view_cost", "stock.read",
             "stock.adjust", "stock.transfer", "stock.inventory", "purchase_orders.read", "purchase_orders.create",
             "purchase_receipts.read", "purchase_receipts.create", "purchase_receipts.confirm", "reports.stock", "dashboard.read"]),
        new("finance", "Financeiro", "Cuida do financeiro e vê as vendas e compras.",
            ["stores.read", "warehouses.read", "units.read", "brands.read", "categories.read", "products.read", "colors.read",
             "partners.read", "partners.create", "partners.update", "partners.delete", "products.view_cost", "stock.read",
             "purchase_orders.read", "purchase_receipts.read", "sales.read", "service_orders.read", "reports.financial", "dashboard.read",
             "financial_accounts.read", "financial_accounts.create", "financial_accounts.update", "financial_accounts.delete",
             "financial_categories.read", "financial_categories.create", "financial_categories.update", "financial_categories.delete",
             "cost_centers.read", "cost_centers.create", "cost_centers.update", "cost_centers.delete",
             "financial_titles.read", "financial_titles.create", "financial_titles.update", "financial_titles.delete",
             "financial_transfers.read", "financial_transfers.create", "financial_transfers.update", "financial_transfers.delete",
             "financial_titles.settle", "financial_titles.cancel", "financial_transactions.read", "financial_transactions.create", "financial_transactions.reverse"]),
    ];

    public static readonly HashSet<string> KnownCodes = Permissions.Select(p => p.Code).ToHashSet(StringComparer.Ordinal);

    public static async Task SyncPermissionsAsync(DbSession db, ILogger logger, CancellationToken ct = default)
    {
        await using var tx = await db.BeginWriteAsync(string.Empty, Guid.Empty, ct);
        await using var batch = new NpgsqlBatch(tx.Connection, tx.Transaction);

        foreach (var p in Permissions)
        {
            var cmd = new NpgsqlBatchCommand("""
                insert into public.permission (code, module, description)
                values ($1, $2, $3)
                on conflict (code) do update
                  set module = excluded.module,
                      description = excluded.description
                """);
            cmd.Parameters.AddWithValue(p.Code);
            cmd.Parameters.AddWithValue(p.Module);
            cmd.Parameters.AddWithValue(p.Description);
            batch.BatchCommands.Add(cmd);
        }

        var cleanup = new NpgsqlBatchCommand("delete from public.permission where not (code = any($1::text[]))");
        cleanup.Parameters.AddWithValue(Permissions.Select(p => p.Code).ToArray());
        batch.BatchCommands.Add(cleanup);

        await batch.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        ApiLog.PermissionsSynced(logger, Permissions.Length);
    }
}
