namespace Decisao.Core.Api.Features.Billing;

public static partial class BillingParityEndpoints
{
    public static void MapBillingParityEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/billing").WithTags("Billing");

        MapRefundReviews(routes);
        group.MapGet("/invoices/{id:guid}", GetInvoiceDetailAsync)
            .WithSummary("Get billing invoice details including refunds and NFS-e summary");

        group.MapGet("/invoices/{id:guid}/checkout", GetInvoiceCheckoutAsync)
            .WithSummary("Get Mercado Pago Checkout Transparente payload and waiting Pix for an open invoice");

        group.MapPost("/invoices/{id:guid}/payments", PayInvoiceAsync)
            .WithSummary("Create a Mercado Pago card or Pix payment for an open invoice");

        group.MapPost("/invoices/{id:guid}/confirm", ConfirmInvoicePaymentAsync)
            .WithSummary("Fetch payment status from Mercado Pago and sync invoice/subscription immediately");

        group.MapGet("/invoices/{id:guid}/nfse/pdf", GetInvoiceNfsePdfAsync)
            .WithSummary("Get presigned URL for the platform NFS-e PDF of a paid invoice");

        group.MapGet("/invoices/{id:guid}/nfse/xml", GetInvoiceNfseXmlAsync)
            .WithSummary("Get presigned URL for the platform NFS-e XML of a paid invoice");

        group.MapPost("/mercadopago/webhook", HandleMercadoPagoWebhookAsync)
            .WithSummary("Receive Mercado Pago payment webhook notifications with HMAC-SHA256 verification");

        group.MapPut("/subscription/plan", ChangeSubscriptionPlanAsync)
            .WithSummary("Upgrade, downgrade, or cancel scheduled plan change for the current company subscription");
    }
}
