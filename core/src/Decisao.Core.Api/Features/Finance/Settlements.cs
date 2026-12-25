using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;

namespace Decisao.Core.Api.Features.Finance;

public static partial class FinanceEndpoints
{
    private static Task<IResult> SettleOneAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct) =>
        SettleAsync(ctx, id, db, ct);

    private static Task<IResult> SettleBatchAsync(HttpContext ctx, DbSession db, CancellationToken ct) =>
        SettleAsync(ctx, null, db, ct);

    private sealed record SettlementItem(int Index, Guid InstallmentId, decimal? Amount, decimal? Expected,
        decimal Interest, decimal Fine, decimal Discount, decimal Fee);

    private static SettlementItem ReadItem(int index, Guid installmentId, JsonObject item)
    {
        decimal? Read(string key) => AuthParitySupport.GetOptionalDecimal(item, key);
        return new(index, installmentId, Read("amount"), Read("expectedRemaining"),
            Read("interest") ?? Read("interestAmount") ?? 0m, Read("fine") ?? Read("fineAmount") ?? 0m,
            Read("discount") ?? Read("discountAmount") ?? 0m, Read("fee") ?? Read("feeAmount") ?? 0m);
    }

    private static DateOnly? PaymentDate(JsonObject body)
    {
        var paidAt = AuthParitySupport.GetOptionalString(body, "paidAt");
        var date = AuthParitySupport.GetOptionalString(body, "paymentDate");
        if (date is not null && paidAt is not null && date != paidAt)
            throw ProblemException.Invalid("paymentDate", "As datas de pagamento devem coincidir.");
        var field = date is null ? "paidAt" : "paymentDate";
        if (date is null && string.IsNullOrWhiteSpace(paidAt)) return null;
        if (!DateOnly.TryParseExact((date ?? paidAt)!.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var result))
            throw ProblemException.BadRequest($"JSON inválido: o valor de '{field}' deve ser uma data (aaaa-mm-dd).");
        if (result > TodayLocal())
            throw ProblemException.Invalid(field, "A data da baixa não pode ser futura.");
        return result;
    }

    private static async Task<IResult> SettleAsync(HttpContext ctx, Guid? id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "financial_titles.settle", ct);
        if (id.HasValue) caller.Require("financial_titles.read");
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: false, ct);
        var accountId = AuthParitySupport.GetOptionalGuid(body, "accountId")
            ?? throw ProblemException.Invalid("accountId", "Informe a conta financeira.");
        var paymentMethodId = AuthParitySupport.GetOptionalGuid(body, "paymentMethodId");
        var paidAt = PaymentDate(body);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        var operation = FinancialOperation.From(tx, caller, body);
        if (await operation.ReplayAsync(id.HasValue ? $"settle/{id}" : "settle-batch", body, ct) is { } replay)
            return replay;

        var itemsList = new List<SettlementItem>();
        if (id.HasValue)
            itemsList.Add(ReadItem(0, id.Value, body));
        else if (body.TryGetPropertyValue("items", out var itemsNode) && itemsNode is JsonArray itemsArr)
        {
            if (itemsArr.Count == 0)
                throw ProblemException.Invalid("items", "Informe ao menos uma parcela.");
            for (var i = 0; i < itemsArr.Count; i++)
            {
                if (itemsArr[i] is not JsonObject itemObj)
                    throw ProblemException.Invalid($"items[{i}]", "Item inválido.");
                var iid = AuthParitySupport.GetOptionalGuid(itemObj, "installmentId")
                    ?? throw ProblemException.Invalid($"items[{i}].installmentId", "não deve ser nulo");
                itemsList.Add(ReadItem(i, iid, itemObj));
            }
        }
        else if (body.TryGetPropertyValue("installmentIds", out var idsNode) && idsNode is JsonArray idsArr && idsArr.Count > 0)
        {
            for (var i = 0; i < idsArr.Count; i++)
            {
                if (idsArr[i] is not JsonValue iv || !iv.TryGetValue<string>(out var s) || !Guid.TryParse(s, out var g))
                    throw ProblemException.Invalid($"installmentIds[{i}]", "UUID inválido.");
                itemsList.Add(new(i, g, null, null, 0m, 0m, 0m, 0m));
            }
        }
        else
        {
            throw ProblemException.Invalid("items", "Informe ao menos uma parcela.");
        }

        var batchTitles = id.HasValue ? null : new Dictionary<Guid, CrudRecord>();
        foreach (var it in itemsList)
        {
            await SettleInstallmentInTxAsync(
                tx, new FinanceKey(caller.TenantId, caller.CompanyUuid, it.InstallmentId, ct), accountId,
                it.Amount, it.Expected, it.Interest, it.Fine, it.Discount, it.Fee,
                paidAt, paymentMethodId, id.HasValue ? string.Empty : $"items[{it.Index}].", batchTitles);
        }
        if (batchTitles is not null)
        {
            foreach (var (titleId, before) in batchTitles)
                await AuditTitleAsync(tx, titleId, before, ct);
        }

        var today = TodayLocal();
        var map = new Dictionary<Guid, FinancialInstallmentResponse>();
        await using (var cmd = tx.CreateCommand($"""
            select {InstallmentSelectCols}
            {InstallmentFromSql}
            where i.tenant_id = $1 and i.company_uuid = $2 and i.id = any($3)
            """))
        {
            cmd.Parameters.AddWithValue(caller.TenantId);
            cmd.Parameters.AddWithValue(caller.CompanyUuid);
            cmd.Parameters.AddWithValue(itemsList.Select(item => item.InstallmentId).ToArray());
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var view = ReadInstallment(r, today);
                map.Add(view.Id, view);
            }
        }
        if (id.HasValue)
            return await operation.CommitAsync(map[id.Value], AppJsonContext.Default.FinancialInstallmentResponse, ct);
        var views = itemsList.Select(item => map[item.InstallmentId]).ToArray();
        return await operation.CommitAsync(views, AppJsonContext.Default.FinancialInstallmentResponseArray, ct);
    }
}
