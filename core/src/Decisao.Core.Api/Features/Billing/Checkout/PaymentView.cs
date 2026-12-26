using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    private static JsonObject BuildPaymentView(MpPayment p)
    {
        JsonObject? pix = null;
        if (p.Method == "pix" && p.QrCode.Length > 0)
        {
            pix = new JsonObject
            {
                ["qrCode"] = p.QrCode,
                ["qrCodeBase64"] = p.QrCodeBase64,
                ["ticketUrl"] = p.TicketUrl,
                ["expiresAt"] = FormatInstantNullable(p.DateOfExpiration)
            };
        }

        return new JsonObject
        {
            ["id"] = p.Id,
            ["status"] = p.Status,
            ["statusDetail"] = p.StatusDetail,
            ["paymentMethod"] = p.Method,
            ["pix"] = pix
        };
    }

    private static async Task<JsonObject> BuildPaymentAnswerAsync(
        DbSession db,
        string companyId,
        Guid invoiceId,
        MpPayment payment,
        CancellationToken ct)
    {
        var invoiceDetail = await db.ReadGlobalAsync(async (conn, token) =>
        {
            var inv = await FindInvoiceAsync(conn, invoiceId, companyId, token)
                ?? throw ProblemException.NotFound("Fatura");
            return await BuildInvoiceDetailAsync(conn, inv, token);
        }, ct);

        return new JsonObject
        {
            ["payment"] = BuildPaymentView(payment),
            ["invoice"] = invoiceDetail
        };
    }
}
