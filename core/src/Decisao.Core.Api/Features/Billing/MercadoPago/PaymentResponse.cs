using System.Globalization;
using System.Text.Json;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private sealed record MpPayment(
        string Id,
        string Status,
        string StatusDetail,
        string ExternalReference,
        decimal TransactionAmount,
        decimal? RefundedAmount,
        string PaymentTypeId,
        string PaymentMethodId,
        DateTimeOffset? DateApproved,
        DateTimeOffset? DateOfExpiration,
        string QrCode,
        string QrCodeBase64,
        string TicketUrl)
    {
        public bool Waiting => Status is "pending" or "in_process" or "authorized";

        public string Method => PaymentMethodId == "pix" || PaymentTypeId == "bank_transfer" ? "pix"
            : PaymentTypeId == "ticket" ? "boleto"
            : PaymentTypeId.Length > 0 ? PaymentTypeId
            : "mercadopago";
    }

    private static MpPayment ParseMpPayment(JsonElement e)
    {
        static string FieldText(JsonElement parent, string name) =>
            parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out var v)
                ? v.ValueKind switch
                {
                    JsonValueKind.String => v.GetString() ?? string.Empty,
                    JsonValueKind.Number => v.GetRawText(),
                    _ => string.Empty
                }
                : string.Empty;

        DateTimeOffset? FieldInstant(string name) =>
            DateTimeOffset.TryParse(FieldText(e, name), CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                ? t.ToUniversalTime()
                : null;

        var txData = e.ValueKind == JsonValueKind.Object
            && e.TryGetProperty("point_of_interaction", out var poi) && poi.ValueKind == JsonValueKind.Object
            && poi.TryGetProperty("transaction_data", out var td)
            ? td
            : default;

        var amount = decimal.TryParse(FieldText(e, "transaction_amount"), NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 0m;

        return new MpPayment(
            Id: FieldText(e, "id"),
            Status: FieldText(e, "status"),
            StatusDetail: FieldText(e, "status_detail"),
            ExternalReference: FieldText(e, "external_reference"),
            TransactionAmount: amount,
            RefundedAmount: decimal.TryParse(FieldText(e, "transaction_amount_refunded"), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var refunded) ? refunded : null,
            PaymentTypeId: FieldText(e, "payment_type_id"),
            PaymentMethodId: FieldText(e, "payment_method_id"),
            DateApproved: FieldInstant("date_approved"),
            DateOfExpiration: FieldInstant("date_of_expiration"),
            QrCode: FieldText(txData, "qr_code"),
            QrCodeBase64: FieldText(txData, "qr_code_base64"),
            TicketUrl: FieldText(txData, "ticket_url"));
    }
}
