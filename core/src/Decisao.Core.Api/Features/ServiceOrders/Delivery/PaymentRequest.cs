using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Auth;
using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private sealed record ParsedDeliverPayment(
        Guid PaymentMethodId,
        decimal Amount,
        short Installments,
        decimal? ReceivedAmount,
        string? AuthorizationCode,
        string? CardBrand,
        string? PixTxid,
        DateOnly? FirstDueDate,
        string? Notes);

    private static List<ParsedDeliverPayment> ParseDeliverPayments(JsonObject body)
    {
        var list = new List<ParsedDeliverPayment>();
        if (!body.TryGetPropertyValue("payments", out var node) || node is null)
            return list;
        if (node is not JsonArray arr)
            throw ProblemException.BadRequest("JSON inválido: 'payments' deve ser uma lista.");

        var errors = new ValidationErrors();
        for (var i = 0; i < arr.Count; i++)
        {
            if (arr[i] is not JsonObject obj)
                throw ProblemException.BadRequest($"JSON inválido: item {i} de 'payments' deve ser um objeto.");

            var pmStr = AuthParitySupport.OptionalString(obj, "paymentMethodId");
            Guid pmId = Guid.Empty;
            if (string.IsNullOrWhiteSpace(pmStr) || !Guid.TryParse(pmStr, out pmId))
                errors.Add($"payments[{i}].paymentMethodId", "não deve ser nulo");

            decimal amt = 0m;
            if (!TryReadDecimal(obj, "amount", out amt) || amt < 0.01m)
                errors.Add($"payments[{i}].amount", "deve ser maior que zero");

            short inst = 1;
            if (obj.TryGetPropertyValue("installments", out var instNode) && instNode is not null)
            {
                if (instNode is not JsonValue iv || !iv.TryGetValue<short>(out inst))
                    throw ProblemException.BadRequest($"JSON inválido: 'payments[{i}].installments' deve ser um inteiro.");
                if (inst < 1 || inst > 48)
                    errors.Add($"payments[{i}].installments", "deve estar entre 1 e 48");
            }

            decimal? received = null;
            if (obj.TryGetPropertyValue("receivedAmount", out var recNode) && recNode is not null)
            {
                if (!TryReadDecimal(obj, "receivedAmount", out var recVal) || recVal < 0m)
                    errors.Add($"payments[{i}].receivedAmount", "deve ser maior ou igual a 0");
                else
                    received = FinanceLedgerService.Scale2(recVal);
            }

            DateOnly? firstDue = null;
            var dueStr = AuthParitySupport.OptionalString(obj, "firstDueDate");
            if (!string.IsNullOrWhiteSpace(dueStr))
            {
                if (!DateOnly.TryParseExact(dueStr.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                    throw ProblemException.BadRequest($"JSON inválido: 'payments[{i}].firstDueDate' deve ser uma data.");
                firstDue = d;
            }

            list.Add(new ParsedDeliverPayment(
                pmId,
                FinanceLedgerService.Scale2(amt),
                inst,
                received,
                AuthParitySupport.OptionalString(obj, "authorizationCode"),
                AuthParitySupport.OptionalString(obj, "cardBrand"),
                AuthParitySupport.OptionalString(obj, "pixTxid"),
                firstDue,
                AuthParitySupport.OptionalString(obj, "notes")));
        }

        errors.ThrowIfAny();
        return list;
    }

    private static bool TryReadDecimal(JsonObject obj, string prop, out decimal value)
    {
        value = 0m;
        if (!obj.TryGetPropertyValue(prop, out var node) || node is not JsonValue jv)
            return false;
        if (jv.TryGetValue<decimal>(out value)) return true;
        if (jv.TryGetValue<string>(out var s) && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out value))
            return true;
        return false;
    }
}
