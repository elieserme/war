namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformBillingPartnersEndpoints
{
    public static void MapPlatformBillingPartnersEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/platform").WithTags("Platform");

        // Invoices (6 ops)
        group.MapGet("/invoices", ListInvoicesAsync)
            .WithSummary("List platform invoices across companies (operator only)");

        group.MapGet("/invoices/{id:guid}", GetInvoiceAsync)
            .WithSummary("Get invoice details with refunds and NFS-e summary (operator only)");

        group.MapPost("/invoices/{id:guid}/due-date", ChangeInvoiceDueDateAsync)
            .WithSummary("Update due date of an open invoice and re-settle subscription (operator only)");

        group.MapPost("/invoices/{id:guid}/mark-paid", MarkInvoicePaidAsync)
            .WithSummary("Manually mark an open invoice as paid (operator only)");

        group.MapPost("/invoices/{id:guid}/nfse", IssueInvoiceNfseAsync)
            .WithSummary("Issue platform NFS-e for a paid invoice (operator only)");

        group.MapPost("/invoices/{id:guid}/refund", RefundInvoiceAsync)
            .WithSummary("Refund a paid invoice (full or partial) and adjust commissions (operator only)");

        // Partner Self-Service Portal (4 ops)
        group.MapGet("/partner", GetMyPartnerAsync)
            .WithSummary("Get authenticated partner profile and balance (partner only)");

        group.MapGet("/partner/commissions", ListMyPartnerCommissionsAsync)
            .WithSummary("List commissions of the authenticated partner (partner only)");

        group.MapGet("/partner/companies", ListMyPartnerCompaniesAsync)
            .WithSummary("List referred companies of the authenticated partner (partner only)");

        group.MapGet("/partner/payouts", ListMyPartnerPayoutsAsync)
            .WithSummary("List payouts of the authenticated partner (partner only)");

        // Partners Operator Management (8 ops)
        group.MapGet("/partners", ListPartnersAsync)
            .WithSummary("List all referral partners (operator only)");

        group.MapPost("/partners", CreatePartnerAsync)
            .WithSummary("Create a new referral partner (operator only)");

        group.MapGet("/partners/{id:guid}", GetPartnerAsync)
            .WithSummary("Get referral partner details and accounts (operator only)");

        group.MapPut("/partners/{id:guid}", UpdatePartnerAsync)
            .WithSummary("Update referral partner details (operator only)");

        group.MapGet("/partners/{id:guid}/commissions", ListPartnerCommissionsAsync)
            .WithSummary("List commissions of a specific partner (operator only)");

        group.MapGet("/partners/{id:guid}/companies", ListPartnerCompaniesAsync)
            .WithSummary("List referred companies of a specific partner (operator only)");

        group.MapGet("/partners/{id:guid}/payouts", ListPartnerPayoutsAsync)
            .WithSummary("List payouts of a specific partner (operator only)");

        group.MapPost("/partners/{id:guid}/payouts", CreatePartnerPayoutAsync)
            .WithSummary("Record a payout settling all unpaid commissions of a partner (operator only)");
    }
}
