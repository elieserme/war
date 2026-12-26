namespace Decisao.Core.Api.Features.Platform;

public static partial class PlatformSupportFiscalEndpoints
{
    private const int MaxBodyLen = 10_000;

    public static void MapPlatformSupportFiscalEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup("/v1/platform").WithTags("Platform");

        // Contacts (5 ops)
        group.MapGet("/contacts", ListContactsAsync)
            .WithSummary("List website contact form messages (operator only)");

        group.MapGet("/contacts/{id:guid}", GetContactAsync)
            .WithSummary("Get contact message details and replies (operator only)");

        group.MapPost("/contacts/{id:guid}/close", CloseContactAsync)
            .WithSummary("Close a contact message (operator only)");

        group.MapPost("/contacts/{id:guid}/reopen", ReopenContactAsync)
            .WithSummary("Reopen a closed contact message (operator only)");

        group.MapPost("/contacts/{id:guid}/replies", ReplyContactAsync)
            .WithSummary("Reply to a contact message and email the sender (operator only)");

        // Support Tickets (5 ops)
        group.MapGet("/support/tickets", ListTicketsAsync)
            .WithSummary("List support tickets across all companies (operator only)");

        group.MapPost("/support/tickets", CreateTicketAsync)
            .WithSummary("Open a support ticket on behalf of an operator for a company user (operator only)");

        group.MapGet("/support/tickets/{id:guid}", GetTicketAsync)
            .WithSummary("Get support ticket details, messages, and attachments (operator only)");

        group.MapPost("/support/tickets/{id:guid}/close", CloseTicketAsync)
            .WithSummary("Close a support ticket and notify the user (operator only)");

        group.MapPost("/support/tickets/{id:guid}/messages", ReplyTicketAsync)
            .WithSummary("Reply to a support ticket as an operator (operator only)");

        // Platform Fiscal Settings & Documents (10 ops)
        group.MapGet("/fiscal/settings", GetFiscalSettingsAsync)
            .WithSummary("Get platform fiscal issuer settings for subscription NFS-e (operator only)");

        group.MapPut("/fiscal/settings", PutFiscalSettingsAsync)
            .WithSummary("Update platform fiscal issuer settings (operator only)");

        group.MapPut("/fiscal/certificate", PutFiscalCertificateAsync)
            .WithSummary("Upload and validate platform A1 digital certificate (multipart or JSON) (operator only)");

        group.MapDelete("/fiscal/certificate", DeleteFiscalCertificateAsync)
            .WithSummary("Remove platform A1 digital certificate (operator only)");

        group.MapGet("/fiscal-documents", ListFiscalDocumentsAsync)
            .WithSummary("List platform subscription NFS-e documents (operator only)");

        group.MapGet("/fiscal-documents/{id:guid}", GetFiscalDocumentAsync)
            .WithSummary("Get platform fiscal document details (operator only)");

        group.MapPost("/fiscal-documents/{id:guid}/cancel", CancelFiscalDocumentAsync)
            .WithSummary("Cancel an authorized platform NFS-e document (operator only)");

        group.MapGet("/fiscal-documents/{id:guid}/pdf", GetFiscalDocumentPdfAsync)
            .WithSummary("Get presigned URL for platform fiscal document PDF (operator only)");

        group.MapPost("/fiscal-documents/{id:guid}/refresh", RefreshFiscalDocumentAsync)
            .WithSummary("Refresh platform fiscal document status (operator only)");

        group.MapGet("/fiscal-documents/{id:guid}/xml", GetFiscalDocumentXmlAsync)
            .WithSummary("Get presigned URL for platform fiscal document XML (operator only)");

        // Dashboard, Audit & Reports (3 ops)
        group.MapGet("/dashboard", GetDashboardAsync)
            .WithSummary("Get platform SaaS KPIs, MRR, revenue, trial conversion, and overdue metrics (operator only)");

        group.MapGet("/audit", ListAuditAsync)
            .WithSummary("List platform audit log entries (operator only)");

        group.MapGet("/reports/{name}", GetReportAsync)
            .WithSummary("Generate platform financial/operational report as JSON or CSV (operator only)");
    }
}
