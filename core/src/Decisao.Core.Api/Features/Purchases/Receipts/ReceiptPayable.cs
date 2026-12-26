using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesEndpoints
{
    private static async Task CreatePayableAsync(DbWriteTx tx, CrudRecord receipt, Guid id, CancellationToken ct)
    {
        var total = receipt.GetDecimal("total");
        if (!receipt.GetBool("generatePayable") || total <= 0m) return;

        var categoryId = receipt.GetGuid("financialCategoryId")
            ?? await FinanceLedgerService.FindSystemCategoryAsync(tx, "2.01", ct);
        if (!categoryId.HasValue) return;

        var baseDate = receipt.Get("invoiceDate") as DateOnly? ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var installments = await FinanceLedgerService.BuildInstallmentsFromTermAsync(tx, receipt.GetGuid("paymentTermId"), baseDate, total, ct);
        var invNum = receipt.GetString("invoiceNumber");
        var titleDesc = string.IsNullOrWhiteSpace(invNum)
            ? $"Compra {receipt.GetString("code")}"
            : $"Compra {receipt.GetString("code")} (NF {invNum.Trim()})";
        await FinanceLedgerService.CreateTitleAsync(tx, new TitleCreateRequest(
            Kind: "payable",
            PartnerId: receipt.GetGuid("supplierId"),
            Description: titleDesc,
            CategoryId: categoryId.Value,
            StoreId: null,
            IssueDate: baseDate,
            TotalAmount: total,
            SourceType: "purchase_receipt",
            SourceId: id,
            DocumentNumber: invNum,
            Installments: installments), ct);
    }
}
