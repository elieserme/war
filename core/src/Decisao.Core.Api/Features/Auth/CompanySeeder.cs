using Decisao.Core.Api.Infrastructure.Data;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Auth;

/// <summary>
/// Port of api/internal/auth/seeder.go: seeds system roles, units, accounts, payment methods/terms,
/// chart of accounts, document sequences, headquarters store, and default warehouse for every new company.
/// </summary>
public static class CompanySeeder
{
    private static readonly (string Code, string Description, short Decimals)[] Units =
    [
        ("UN", "Unidade", 0), ("KG", "Quilograma", 3), ("G", "Grama", 0), ("L", "Litro", 3),
        ("ML", "Mililitro", 0), ("M", "Metro", 2), ("M2", "Metro quadrado", 2), ("CX", "Caixa", 0),
        ("PC", "Peça", 0), ("PAR", "Par", 0), ("HR", "Hora", 2)
    ];

    private static readonly (string Name, string Kind, int Days, short MaxInstallments, bool Receivable)[] PaymentMethods =
    [
        ("Dinheiro", "cash", 0, 1, false),
        ("PIX", "pix", 0, 1, false),
        ("Cartão de débito", "debit_card", 1, 1, false),
        ("Cartão de crédito", "credit_card", 30, 12, false),
        ("Boleto", "bank_slip", 0, 1, true),
        ("Transferência", "bank_transfer", 0, 1, false),
        ("Crediário", "store_credit", 0, 12, true)
    ];

    private static readonly (string Name, string InstallmentsJson)[] PaymentTerms =
    [
        ("À vista", """[{"days":0,"percent":"100"}]"""),
        ("30 dias", """[{"days":30,"percent":"100"}]"""),
        ("30/60", """[{"days":30,"percent":"50"},{"days":60,"percent":"50"}]"""),
        ("30/60/90", """[{"days":30,"percent":"33.3334"},{"days":60,"percent":"33.3333"},{"days":90,"percent":"33.3333"}]""")
    ];

    private static readonly (string Root, string Code, string Name, string DreGroup)[] FinancialCategories =
    [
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

    private static readonly (string Key, string Prefix)[] Sequences =
    [
        ("sales_order", "PV-"), ("sales_quote", "ORC-"), ("purchase_order", "PC-"), ("purchase_receipt", "REC-"),
        ("service_order", "OS-"), ("financial_title", "TIT-"), ("stock_transfer", "TRF-"), ("inventory_count", "INV-")
    ];

    public static async Task<Guid> SeedAsync(DbWriteTx tx, string companyId, CancellationToken ct)
    {
        var now = tx.Now;
        var actor = tx.ActorId == Guid.Empty ? (object)DBNull.Value : tx.ActorId;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        Guid ownerRoleId = Guid.Empty;

        await using var batch = new NpgsqlBatch(tx.Connection, tx.Transaction);

        foreach (var r in PermissionCatalog.SystemRoles)
        {
            var id = Guid.CreateVersion7();
            if (r.Code == PermissionCatalog.OwnerRole)
                ownerRoleId = id;

            var cmd = new NpgsqlBatchCommand("""
                insert into role (company_uuid, id, created_at, created_by, updated_at, updated_by, code, name, description, is_system, permission_codes)
                values (public.core_company($1), $2, $3, $4, $3, $4, $5, $6, $7, true, $8)
                """);
            cmd.Parameters.AddWithValue(companyId);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(actor);
            cmd.Parameters.AddWithValue(r.Code);
            cmd.Parameters.AddWithValue(r.Name);
            cmd.Parameters.AddWithValue(r.Description);
            cmd.Parameters.AddWithValue(r.Permissions);
            batch.BatchCommands.Add(cmd);
        }

        foreach (var u in Units)
        {
            var cmd = new NpgsqlBatchCommand("""
                insert into unit (company_uuid, id, created_at, created_by, updated_at, updated_by, code, description, decimals)
                values (public.core_company($1), $2, $3, $4, $3, $4, $5, $6, $7)
                """);
            cmd.Parameters.AddWithValue(companyId);
            cmd.Parameters.AddWithValue(Guid.CreateVersion7());
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(actor);
            cmd.Parameters.AddWithValue(u.Code);
            cmd.Parameters.AddWithValue(u.Description);
            cmd.Parameters.AddWithValue(u.Decimals);
            batch.BatchCommands.Add(cmd);
        }

        var accounts = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var (name, kind) in new[] { ("Caixa da loja", "cash"), ("Conta bancária", "checking"), ("Cartões a receber", "card_receivables") })
        {
            var id = Guid.CreateVersion7();
            accounts[kind] = id;
            var cmd = new NpgsqlBatchCommand("""
                insert into financial_account (company_uuid, id, created_at, created_by, updated_at, updated_by, name, kind, opening_balance, opening_date, current_balance)
                values (public.core_company($1), $2, $3, $4, $3, $4, $5, $6, 0.00, $7, 0.00)
                """);
            cmd.Parameters.AddWithValue(companyId);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(actor);
            cmd.Parameters.AddWithValue(name);
            cmd.Parameters.AddWithValue(kind);
            cmd.Parameters.AddWithValue(today);
            batch.BatchCommands.Add(cmd);
        }

        for (var i = 0; i < PaymentMethods.Length; i++)
        {
            var m = PaymentMethods[i];
            Guid? accountId = m.Kind switch
            {
                "cash" => accounts["cash"],
                "pix" or "bank_transfer" => accounts["checking"],
                "debit_card" or "credit_card" => accounts["card_receivables"],
                _ => null
            };
            var cmd = new NpgsqlBatchCommand("""
                insert into payment_method (company_uuid, id, created_at, created_by, updated_at, updated_by, name, kind, financial_account_id,
                    fee_percent, days_to_settle, max_installments, generates_receivable, allows_change, available_in_pos, sort_order, active)
                values (public.core_company($1), $2, $3, $4, $3, $4, $5, $6, $7, 0.0000, $8, $9, $10, $11, true, $12, true)
                """);
            cmd.Parameters.AddWithValue(companyId);
            cmd.Parameters.AddWithValue(Guid.CreateVersion7());
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(actor);
            cmd.Parameters.AddWithValue(m.Name);
            cmd.Parameters.AddWithValue(m.Kind);
            cmd.Parameters.AddWithValue(accountId.HasValue ? (object)accountId.Value : DBNull.Value);
            cmd.Parameters.AddWithValue(m.Days);
            cmd.Parameters.AddWithValue(m.MaxInstallments);
            cmd.Parameters.AddWithValue(m.Receivable);
            cmd.Parameters.AddWithValue(m.Kind == "cash");
            cmd.Parameters.AddWithValue(i + 1);
            batch.BatchCommands.Add(cmd);
        }

        foreach (var (name, installments) in PaymentTerms)
        {
            var cmd = new NpgsqlBatchCommand("""
                insert into payment_term (company_uuid, id, created_at, created_by, updated_at, updated_by, name, installments, active)
                values (public.core_company($1), $2, $3, $4, $3, $4, $5, $6, true)
                """);
            cmd.Parameters.AddWithValue(companyId);
            cmd.Parameters.AddWithValue(Guid.CreateVersion7());
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(actor);
            cmd.Parameters.AddWithValue(name);
            cmd.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = installments });
            batch.BatchCommands.Add(cmd);
        }

        var roots = new Dictionary<string, (Guid Id, string Kind)>(StringComparer.Ordinal);
        foreach (var (code, name, kind) in new[] { ("1", "Receitas", "income"), ("2", "Despesas", "expense") })
        {
            var id = Guid.CreateVersion7();
            roots[code] = (id, kind);
            var cmd = new NpgsqlBatchCommand("""
                insert into financial_category (company_uuid, id, created_at, created_by, updated_at, updated_by, parent_id, code, name, kind, dre_group, is_system, active)
                values (public.core_company($1), $2, $3, $4, $3, $4, null, $5, $6, $7, null, true, true)
                """);
            cmd.Parameters.AddWithValue(companyId);
            cmd.Parameters.AddWithValue(id);
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(actor);
            cmd.Parameters.AddWithValue(code);
            cmd.Parameters.AddWithValue(name);
            cmd.Parameters.AddWithValue(kind);
            batch.BatchCommands.Add(cmd);
        }

        foreach (var (rootCode, code, name, dreGroup) in FinancialCategories)
        {
            var parent = roots[rootCode];
            var cmd = new NpgsqlBatchCommand("""
                insert into financial_category (company_uuid, id, created_at, created_by, updated_at, updated_by, parent_id, code, name, kind, dre_group, is_system, active)
                values (public.core_company($1), $2, $3, $4, $3, $4, $5, $6, $7, $8, $9, true, true)
                """);
            cmd.Parameters.AddWithValue(companyId);
            cmd.Parameters.AddWithValue(Guid.CreateVersion7());
            cmd.Parameters.AddWithValue(now);
            cmd.Parameters.AddWithValue(actor);
            cmd.Parameters.AddWithValue(parent.Id);
            cmd.Parameters.AddWithValue(code);
            cmd.Parameters.AddWithValue(name);
            cmd.Parameters.AddWithValue(parent.Kind);
            cmd.Parameters.AddWithValue(dreGroup);
            batch.BatchCommands.Add(cmd);
        }

        foreach (var (key, prefix) in Sequences)
        {
            var cmd = new NpgsqlBatchCommand("""
                insert into document_sequence (company_uuid, key, prefix, padding, next_value)
                values (public.core_company($1), $2, $3, 6, 1)
                """);
            cmd.Parameters.AddWithValue(companyId);
            cmd.Parameters.AddWithValue(key);
            cmd.Parameters.AddWithValue(prefix);
            batch.BatchCommands.Add(cmd);
        }

        var storeId = Guid.CreateVersion7();
        var storeCmd = new NpgsqlBatchCommand("""
            insert into store (company_uuid, id, created_at, created_by, updated_at, updated_by, name, cnpj, is_headquarters)
            values (public.core_company($1), $2, $3, $4, $3, $4, 'MATRIZ', $5, true)
            """);
        storeCmd.Parameters.AddWithValue(companyId);
        storeCmd.Parameters.AddWithValue(storeId);
        storeCmd.Parameters.AddWithValue(now);
        storeCmd.Parameters.AddWithValue(actor);
        storeCmd.Parameters.AddWithValue(companyId.Length == 14 ? (object)companyId : DBNull.Value);
        batch.BatchCommands.Add(storeCmd);

        var whCmd = new NpgsqlBatchCommand("""
            insert into warehouse (company_uuid, id, created_at, created_by, updated_at, updated_by, store_id, code, name, is_default, allow_sale, active)
            values (public.core_company($1), $2, $3, $4, $3, $4, $5, 'D01', 'Principal', true, true, true)
            """);
        whCmd.Parameters.AddWithValue(companyId);
        whCmd.Parameters.AddWithValue(Guid.CreateVersion7());
        whCmd.Parameters.AddWithValue(now);
        whCmd.Parameters.AddWithValue(actor);
        whCmd.Parameters.AddWithValue(storeId);
        batch.BatchCommands.Add(whCmd);

        await batch.ExecuteNonQueryAsync(ct);
        return ownerRoleId;
    }
}
