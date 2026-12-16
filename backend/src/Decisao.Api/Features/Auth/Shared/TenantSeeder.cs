using Decisao.Api.Common;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Infrastructure.Persistence;

namespace Decisao.Api.Features.Auth.Shared;

/// <summary>
/// The rows every new company starts with (02 §11): the system roles, units, the cash and bank
/// accounts, payment methods and terms, the chart of accounts, the document numbering and the
/// head office with its warehouse. Added in the signup write, without history.
/// </summary>
public static class TenantSeeder
{
    private static readonly (string Code, string Description, short Decimals)[] Units =
    [
        ("UN", "Unidade", 0), ("KG", "Quilograma", 3), ("G", "Grama", 0), ("L", "Litro", 3),
        ("ML", "Mililitro", 0), ("M", "Metro", 2), ("M2", "Metro quadrado", 2), ("CX", "Caixa", 0),
        ("PC", "Peça", 0), ("PAR", "Par", 0), ("HR", "Hora", 2),
    ];

    private static readonly (string Name, string Kind, int Days, short Installments, bool Receivable)[] Methods =
    [
        ("Dinheiro", "cash", 0, 1, false),
        ("PIX", "pix", 0, 1, false),
        ("Cartão de débito", "debit_card", 1, 1, false),
        ("Cartão de crédito", "credit_card", 30, 12, false),
        ("Boleto", "bank_slip", 0, 1, true),
        ("Transferência", "bank_transfer", 0, 1, false),
        ("Crediário", "store_credit", 0, 12, true),
    ];

    private static readonly (string Name, string Installments)[] Terms =
    [
        ("À vista", """[{"days":0,"percent":"100"}]"""),
        ("30 dias", """[{"days":30,"percent":"100"}]"""),
        ("30/60", """[{"days":30,"percent":"50"},{"days":60,"percent":"50"}]"""),
        ("30/60/90", """[{"days":30,"percent":"33.3334"},{"days":60,"percent":"33.3333"},{"days":90,"percent":"33.3333"}]"""),
    ];

    private static readonly (string Root, string Code, string Name, string Dre)[] Categories =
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
        ("service_order", "OS-"), ("financial_title", "TIT-"), ("stock_transfer", "TRF-"), ("inventory_count", "INV-"),
    ];

    /// <summary>Adds the seed of the company of the context; answers the owner role</summary>
    public static async Task<Role> Seed(AppDbContext db, string company)
    {
        Role? owner = null;
        var roles = new List<Role>();
        var units = new List<Unit>();
        var financialAccounts = new List<FinancialAccount>();
        var methods = new List<PaymentMethod>();
        var terms = new List<PaymentTerm>();
        var categories = new List<FinancialCategory>();
        var sequences = new List<DocumentSequence>();
        foreach (var r in Catalog.Roles)
        {
            var role = new Role
            {
                Id = Ids.New(), Code = r.Code, Name = r.Name, Description = r.Description, IsSystem = true,
                PermissionCodes = [.. r.Permissions],
            };
            roles.Add(role);
            if (r.Code == Common.Security.Access.OwnerRole)
            {
                owner = role;
            }
        }
        foreach (var (code, description, decimals) in Units)
        {
            units.Add(new Unit { Id = Ids.New(), Code = code, Description = description, Decimals = decimals });
        }
        var accounts = new Dictionary<string, Guid>();
        foreach (var (name, kind) in new[] { ("Caixa da loja", "cash"), ("Conta bancária", "checking"), ("Cartões a receber", "card_receivables") })
        {
            var id = Ids.New();
            financialAccounts.Add(new FinancialAccount
            {
                Id = id, Name = name, Kind = kind, OpeningBalance = 0.00m, OpeningDate = Clock.Today(), CurrentBalance = 0.00m,
            });
            accounts[kind] = id;
        }
        var order = 0;
        foreach (var m in Methods)
        {
            Guid? account = m.Kind switch
            {
                "cash" => accounts["cash"],
                "pix" or "bank_transfer" => accounts["checking"],
                "debit_card" or "credit_card" => accounts["card_receivables"],
                _ => null,
            };
            methods.Add(new PaymentMethod
            {
                Id = Ids.New(), Name = m.Name, Kind = m.Kind, FinancialAccountId = account, FeePercent = 0.0000m,
                DaysToSettle = m.Days, MaxInstallments = m.Installments, GeneratesReceivable = m.Receivable,
                AllowsChange = m.Kind == "cash", AvailableInPos = true, SortOrder = ++order, Active = true,
            });
        }
        foreach (var (name, installments) in Terms)
        {
            terms.Add(new PaymentTerm { Id = Ids.New(), Name = name, Installments = installments, Active = true });
        }
        var roots = new Dictionary<string, (Guid Id, string Kind)>();
        foreach (var (code, name, kind) in new[] { ("1", "Receitas", "income"), ("2", "Despesas", "expense") })
        {
            var id = Ids.New();
            categories.Add(new FinancialCategory { Id = id, Code = code, Name = name, Kind = kind, IsSystem = true, Active = true });
            roots[code] = (id, kind);
        }
        foreach (var (root, code, name, dre) in Categories)
        {
            var parent = roots[root];
            categories.Add(new FinancialCategory
            {
                Id = Ids.New(), ParentId = parent.Id, Code = code, Name = name, Kind = parent.Kind, DreGroup = dre,
                IsSystem = true, Active = true,
            });
        }
        foreach (var (key, prefix) in Sequences)
        {
            sequences.Add(new DocumentSequence { Key = key, Prefix = prefix, Padding = 6, NextValue = 1 });
        }
        var store = Ids.New();
        var sql = db.Sql;
        await sql.InsertMany(roles);
        await sql.InsertMany(units);
        await sql.InsertMany(financialAccounts);
        await sql.InsertMany(methods);
        await sql.InsertMany(terms);
        await sql.InsertMany(categories);
        await sql.InsertMany(sequences);
        await sql.Insert(new Store { Id = store, Name = "MATRIZ", Cnpj = company.Length == 14 ? company : null, IsHeadquarters = true });
        await sql.Insert(new Warehouse
        {
            Id = Ids.New(), StoreId = store, Code = "D01", Name = "Principal", IsDefault = true, AllowSale = true, Active = true,
        });
        return owner!;
    }
}
