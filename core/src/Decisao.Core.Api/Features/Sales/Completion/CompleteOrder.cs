using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Sales;

public static partial class SalesEndpoints
{
    private static async Task<IResult> CompleteOrderAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "sales.complete", ct);
        var body = await AuthParitySupport.ReadJsonObjectAsync(ctx, allowEmpty: true, ct);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        var existing = await FindVisibleForUpdateAsync(tx, caller, id, ct);

        var status = existing.GetString("status") ?? string.Empty;
        if (status is not ("draft" or "quote" or "confirmed"))
            throw GenericCrudEngine.InvalidDocumentStatus(status, "concluir");

        if (status == "quote" && existing.Get("validUntil") is DateOnly vu && vu < TodayLocal())
            throw ProblemException.Conflict("quote_expired", "O orçamento venceu.");

        var order = existing.Clone();
        if (body.Count > 0)
        {
            if (!body.TryGetPropertyValue("payments", out var payNode) || payNode is null)
                throw ProblemException.Invalid("payments", "não deve ser nulo");
            if (payNode is not JsonArray arr)
                throw ProblemException.BadRequest("JSON inválido: 'payments' deve ser uma lista.");

            order.Children[1].Clear();
            var paySpec = OrderSpec.Children[1];
            var errors = new ValidationErrors();
            for (var i = 0; i < arr.Count; i++)
            {
                if (arr[i] is not JsonObject pObj)
                    throw ProblemException.BadRequest($"JSON inválido: item {i} de 'payments' deve ser um objeto.");

                var row = new ChildRow(paySpec.Fields.Count);
                var pmStr = AuthParitySupport.OptionalString(pObj, "paymentMethodId");
                if (string.IsNullOrWhiteSpace(pmStr) || !Guid.TryParse(pmStr, out var pmGuid))
                    errors.Add($"payments[{i}].paymentMethodId", "não deve ser nulo");
                else
                    row.Set(paySpec, "paymentMethodId", pmGuid);

                if (!TryReadDecimal(pObj, "amount", out var amt) || amt < 0.01m)
                    errors.Add($"payments[{i}].amount", "deve ser maior que zero");
                else
                    row.Set(paySpec, "amount", FinanceLedgerService.Scale2(amt));

                short inst = 1;
                if (pObj.TryGetPropertyValue("installments", out var instNode) && instNode is not null)
                {
                    if (instNode is not JsonValue iv || !iv.TryGetValue<short>(out inst))
                        throw ProblemException.BadRequest($"JSON inválido: 'payments[{i}].installments' deve ser um número inteiro.");
                    if (inst < 1 || inst > 48)
                        errors.Add($"payments[{i}].installments", "deve estar entre 1 e 48");
                }
                row.Set(paySpec, "installments", inst);

                if (pObj.TryGetPropertyValue("receivedAmount", out var recNode) && recNode is not null)
                {
                    if (!TryReadDecimal(pObj, "receivedAmount", out var recVal) || recVal < 0m)
                        errors.Add($"payments[{i}].receivedAmount", "deve ser maior ou igual a 0");
                    else
                        row.Set(paySpec, "receivedAmount", FinanceLedgerService.Scale2(recVal));
                }

                row.Set(paySpec, "authorizationCode", AuthParitySupport.OptionalString(pObj, "authorizationCode"));
                row.Set(paySpec, "cardBrand", AuthParitySupport.OptionalString(pObj, "cardBrand"));
                row.Set(paySpec, "pixTxid", AuthParitySupport.OptionalString(pObj, "pixTxid"));
                var dueStr = AuthParitySupport.OptionalString(pObj, "firstDueDate");
                if (!string.IsNullOrWhiteSpace(dueStr))
                {
                    if (!DateOnly.TryParseExact(dueStr.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                        throw ProblemException.BadRequest($"JSON inválido: 'payments[{i}].firstDueDate' deve ser uma data.");
                    row.Set(paySpec, "firstDueDate", d);
                }
                row.Set(paySpec, "notes", AuthParitySupport.OptionalString(pObj, "notes"));
                order.Children[1].Add(row);
            }
            errors.ThrowIfAny();
        }

        await CompleteOrderInTxAsync(tx, caller, existing, order, status, ct);
        await tx.CommitAsync(ct);

        return GenericCrudEngine.WriteRecordResult(caller, order, ctx.RequestServices);
    }

    private static bool TryReadDecimal(JsonObject obj, string prop, out decimal value)
    {
        value = 0m;
        if (!obj.TryGetPropertyValue(prop, out var node) || node is not JsonValue jv) return false;
        if (jv.TryGetValue<decimal>(out value)) return true;
        if (jv.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out value))
            return true;
        return false;
    }

    // Quick sales and explicit completion share one transaction. Only the caller may commit it.
    private static async Task CompleteOrderInTxAsync(DbWriteTx tx, CallerContext caller, CrudRecord existing, CrudRecord order, string status, CancellationToken ct)
    {
        var validated = order.Preloaded as ValidatedSale;
        var settings = validated?.Settings
            ?? await CompanyParityEndpoints.LoadSettingsAsync(tx.Connection, tx.Transaction, caller.CompanyId, ct);
        var (methods, revenueCategory, feeCategory) = await LoadSalePaymentsAsync(tx, caller, order.Children[1], ct);
        var payments = ValidateSalePayments(order, methods);
        var session = await AssignCashSessionAsync(tx, caller, order, payments.HasCash && settings.RequireCashSession, ct);

        await MoveSaleStockAsync(tx, order, status, validated, settings.AllowNegativeStock, ct);
        await PostSalePaymentsAsync(tx, caller, order, payments, session, revenueCategory, feeCategory, ct);

        order.Set("paidAmount", FinanceLedgerService.Scale2(payments.Total));
        order.Set("changeAmount", FinanceLedgerService.Scale2(payments.Change));
        order.Set("status", "completed");
        order.Set("completedAt", tx.Now);
        await GenericCrudEngine.UpdateRecordAsync(tx, existing, order, ct);
    }
}
