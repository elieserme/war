using System.Text.RegularExpressions;
using Decisao.Api.Tests.Support;
using Decisao.Api.Util;

namespace Decisao.Api.Tests.Core;

// The CHECK constraints of the enums (Core/Checks.cs) take exactly the values of /v1/enums
public sealed partial class ChecksTest(ApiFactory factory) : ApiTest(factory)
{
    private static readonly (string Enum, string Constraint)[] Columns =
    [
        ("personType", "ck_partner_person_type"),
        ("ieIndicator", "ck_partner_ie_indicator"),
        ("addressKind", "ck_partner_address_kind"),
        ("productKind", "ck_product_kind"),
        ("productKind", "ck_service_order_item_kind"),
        ("paymentMethodKind", "ck_payment_method_kind"),
        ("financialAccountKind", "ck_financial_account_kind"),
        ("financialCategoryKind", "ck_financial_category_kind"),
        ("dreGroup", "ck_financial_category_dre_group"),
        ("inventoryScope", "ck_inventory_count_scope"),
        ("stockMovementReason", "ck_stock_movement_reason"),
        ("stockTransferStatus", "ck_stock_transfer_status"),
        ("inventoryCountStatus", "ck_inventory_count_status"),
        ("purchaseOrderStatus", "ck_purchase_order_status"),
        ("purchaseReceiptStatus", "ck_purchase_receipt_status"),
        ("salesChannel", "ck_sales_order_channel"),
        ("salesOrderStatus", "ck_sales_order_status"),
        ("cashSessionStatus", "ck_cash_session_status"),
        ("financialTitleKind", "ck_financial_title_kind"),
        ("financialTitleStatus", "ck_financial_title_status"),
        ("financialInstallmentStatus", "ck_financial_installment_status"),
        ("financialTransactionKind", "ck_financial_transaction_kind"),
        ("serviceOrderStatus", "ck_service_order_status"),
        ("serviceOrderPriority", "ck_service_order_priority"),
        ("serviceLocation", "ck_service_order_service_location"),
    ];

    [GeneratedRegex("'([^']*)'")]
    private static partial Regex Literal();

    [Fact]
    public async Task EveryEnumColumnTakesTheValuesOfTheEnum()
    {
        var definitions = (await Api.Database.Query(
                "select conname, pg_get_constraintdef(oid) from pg_constraint where contype = 'c' and connamespace = 'public'::regnamespace"))
            .ToDictionary(r => (string)r[0]!, r => (string)r[1]!);
        Assert.True(definitions.Count >= 50, $"Only {definitions.Count} CHECK constraints");
        foreach (var (name, constraint) in Columns)
        {
            Assert.True(definitions.TryGetValue(constraint, out var definition), "No " + constraint);
            var allowed = Literal().Matches(definition).Select(m => m.Groups[1].Value).Order().ToList();
            Assert.True(Enums.All[name].Select(o => o.Value).Order().SequenceEqual(allowed), $"{constraint}: {definition}");
        }
    }

    [Fact]
    public async Task TheDatabaseRefusesAValueOutsideTheChecks()
    {
        var owner = await Api.Signup("Loja A");
        var product = await Product(owner, "P1");
        foreach (var sql in new[]
        {
            "update product set kind = 'gadget' where id = $1",
            "update product set origin = 9 where id = $1",
            "update product set warranty_days = -1 where id = $1",
        })
        {
            var error = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => Api.Database.Execute(sql, Guid.Parse(product)));
            Assert.Equal("23514", error.SqlState);
        }
        Assert.Equal(1, await Api.Database.Execute("update product set kind = 'service' where id = $1", Guid.Parse(product)));
    }
}
