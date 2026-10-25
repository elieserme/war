using Decisao.Api.Core;
using Decisao.Api.Finance;
using Decisao.Api.Registers;
using Decisao.Api.Stock;

namespace Decisao.Api.Auth;

/// <summary>
/// The rows every new company starts with (02 §11), as the Java tenant migrations seed
/// them: the system roles, units, the cash and bank accounts, payment methods and terms,
/// the chart of accounts, the document numbering and the head office with its warehouse.
/// Runs in the company (AppDb.Tenant), inside the signup transaction.
/// </summary>
public static class Seeder
{
    private static readonly (string Code, string Description, short Decimals)[] Units =
    [
        ("UN", "Unidade", 0), ("KG", "Quilograma", 3), ("G", "Grama", 0), ("L", "Litro", 3), ("ML", "Mililitro", 0),
        ("M", "Metro", 2), ("M2", "Metro quadrado", 2), ("CX", "Caixa", 0), ("PC", "Peça", 0), ("PAR", "Par", 0),
        ("HR", "Hora", 2),
    ];

    private static readonly (string Name, string Kind, int Days, short Installments, bool Receivable)[] Methods =
    [
        ("Dinheiro", "cash", 0, 1, false), ("PIX", "pix", 0, 1, false), ("Cartão de débito", "debit_card", 1, 1, false),
        ("Cartão de crédito", "credit_card", 30, 12, false), ("Boleto", "bank_slip", 0, 1, true),
        ("Transferência", "bank_transfer", 0, 1, false), ("Crediário", "store_credit", 0, 12, true),
    ];

    private static readonly (string Name, (int Days, decimal Percent)[] Installments)[] Terms =
    [
        ("À vista", [(0, 100m)]), ("30 dias", [(30, 100m)]), ("30/60", [(30, 50m), (60, 50m)]),
        ("30/60/90", [(30, 33.3334m), (60, 33.3333m), (90, 33.3333m)]),
    ];

    private static readonly (string Parent, string Code, string Name, string DreGroup)[] Categories =
    [
        ("1", "1.01", "Vendas de mercadorias", "gross_revenue"), ("1", "1.02", "Prestação de serviços", "gross_revenue"),
        ("1", "1.03", "Outras receitas", "other"), ("2", "2.01", "Compras de mercadorias", "cogs"),
        ("2", "2.02", "Fornecedores", "operating_expenses"), ("2", "2.03", "Salários", "operating_expenses"),
        ("2", "2.04", "Pró-labore", "operating_expenses"), ("2", "2.05", "Aluguel", "operating_expenses"),
        ("2", "2.06", "Energia", "operating_expenses"), ("2", "2.07", "Água", "operating_expenses"),
        ("2", "2.08", "Internet/Telefone", "operating_expenses"), ("2", "2.09", "Impostos (DAS)", "deductions"),
        ("2", "2.10", "Tarifas bancárias", "financial_expenses"), ("2", "2.11", "Taxas de cartão", "financial_expenses"),
        ("2", "2.12", "Marketing", "operating_expenses"), ("2", "2.13", "Manutenção", "operating_expenses"),
        ("2", "2.14", "Outras despesas", "other"),
    ];

    private static readonly (string Key, string Prefix)[] Sequences =
    [
        ("sales_order", "PV-"), ("sales_quote", "ORC-"), ("purchase_order", "PC-"), ("purchase_receipt", "REC-"),
        ("service_order", "OS-"), ("financial_title", "TIT-"), ("stock_transfer", "TRF-"), ("inventory_count", "INV-"),
    ];

    // Adds the seed; answers the owner role, for the first membership
    public static Role Seed(AppDb db, string companyId)
    {
        Role? owner = null;
        foreach (var (code, name, description, permissions) in Catalog.Roles)
        {
            var role = new Role
            {
                Id = Ids.New(),
                Code = code,
                Name = name,
                Description = description,
                IsSystem = true,
                PermissionCodes = [.. permissions],
            };
            db.Add(role);
            if (code == Role.Owner)
            {
                owner = role;
            }
        }
        foreach (var (code, description, decimals) in Units)
        {
            db.Add(new Unit { Id = Ids.New(), Code = code, Description = description, Decimals = decimals });
        }
        var cash = Account("Caixa da loja", "cash");
        var bank = Account("Conta bancária", "checking");
        var cards = Account("Cartões a receber", "card_receivables");
        db.AddRange(cash, bank, cards);
        var order = 0;
        foreach (var (name, kind, days, installments, receivable) in Methods)
        {
            db.Add(new PaymentMethod
            {
                Id = Ids.New(),
                Name = name,
                Kind = kind,
                FinancialAccountId = kind switch
                {
                    "cash" => cash.Id,
                    "pix" or "bank_transfer" => bank.Id,
                    "debit_card" or "credit_card" => cards.Id,
                    _ => null,
                },
                DaysToSettle = days,
                MaxInstallments = installments,
                GeneratesReceivable = receivable,
                AllowsChange = kind == "cash",
                SortOrder = ++order,
                FeePercent = 0.0000m,
            });
        }
        foreach (var (name, installments) in Terms)
        {
            db.Add(new PaymentTerm
            {
                Id = Ids.New(),
                Name = name,
                Installments = installments.Select(i => new PaymentTerm.Installment { Days = i.Days, Percent = i.Percent }).ToList(),
            });
        }
        var roots = new Dictionary<string, FinancialCategory>
        {
            ["1"] = new() { Id = Ids.New(), Code = "1", Name = "Receitas", Kind = "income", IsSystem = true },
            ["2"] = new() { Id = Ids.New(), Code = "2", Name = "Despesas", Kind = "expense", IsSystem = true },
        };
        db.AddRange(roots.Values);
        foreach (var (parent, code, name, dreGroup) in Categories)
        {
            db.Add(new FinancialCategory
            {
                Id = Ids.New(),
                ParentId = roots[parent].Id,
                Code = code,
                Name = name,
                Kind = roots[parent].Kind,
                DreGroup = dreGroup,
                IsSystem = true,
            });
        }
        foreach (var (key, prefix) in Sequences)
        {
            db.Add(new DocumentSequence { Key = key, Prefix = prefix, Padding = 6, NextValue = 1 });
        }
        var store = new Store { Id = Ids.New(), Name = "MATRIZ", Cnpj = companyId.Length == 14 ? companyId : null };
        db.Add(store);
        db.Add(new Warehouse { Id = Ids.New(), StoreId = store.Id, Code = "D01", Name = "Principal", IsDefault = true });
        return owner!;
    }

    private static FinancialAccount Account(string name, string kind) => new()
    {
        Id = Ids.New(),
        Name = name,
        Kind = kind,
        OpeningBalance = 0.00m,
        CurrentBalance = 0.00m,
    };
}
