using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex SimpleEmailRegex();

    private static async Task<IResult> EmailDocumentAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        var body = await ReadJsonObjectAsync(ctx, required: false, ct);

        var emails = new List<string>();
        var errors = new ValidationErrors();
        if (body is not null && body.TryGetPropertyValue("emails", out var emailsNode) && emailsNode is not null)
        {
            if (emailsNode is not JsonArray arr)
            {
                errors.Add("emails", "Informe uma lista de e-mails.");
            }
            else
            {
                if (arr.Count > 5)
                    errors.Add("emails", "Até 5 endereços.");
                for (var i = 0; i < arr.Count; i++)
                {
                    var val = arr[i]?.GetValueKind() == JsonValueKind.String ? arr[i]!.GetValue<string>().Trim() : string.Empty;
                    if (val.Length == 0 || val.Length > 254 || !SimpleEmailRegex().IsMatch(val))
                        errors.Add($"emails[{i}]", "E-mail inválido.");
                    else
                        emails.Add(val);
                }
            }
        }
        errors.ThrowIfAny();

        var doc = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);
        if (doc.Status != "authorized")
            throw InvalidStatus(doc.Status, "enviar por e-mail");

        var (companyName, fallbackEmail) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            string? customerEmail = null;
            if (doc.SourceType == "service_order")
            {
                var pCmd = conn.Sql("""
                    select p.email
                    from active_service_order so
                    join active_partner p on p.company_uuid = so.company_uuid and p.id = so.customer_id
                    where so.tenant_id = $1 and so.company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                      and so.id = $3
                    """);
                customerEmail = await pCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, doc.SourceId], token) as string;
            }
            else if (doc.SourceType == "sales_order")
            {
                var pCmd = conn.Sql("""
                    select p.email
                    from active_sales_order so
                    join active_partner p on p.company_uuid = so.company_uuid and p.id = so.customer_id
                    where so.tenant_id = $1 and so.company_uuid = $2
                      and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                      and so.id = $3
                    """);
                customerEmail = await pCmd.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, doc.SourceId], token) as string;
            }

            var cCmd = conn.Sql("select coalesce(nullif(trade_name, ''), legal_name) from company where id = $1");
            var cname = await cCmd.ExecuteScalarAsync([caller.CompanyId], token) as string ?? "decisao.net";
            return (cname, string.IsNullOrWhiteSpace(customerEmail) ? null : customerEmail.Trim());
        }, ct);

        if (emails.Count == 0 && !string.IsNullOrWhiteSpace(fallbackEmail))
            emails.Add(fallbackEmail);

        if (emails.Count == 0)
            throw ProblemException.Invalid("emails", "O cliente não tem e-mail cadastrado. Informe ao menos um destinatário.");

        var kindLabel = doc.Kind switch
        {
            "nfse" => "NFS-e",
            "nfce" => "NFC-e",
            _ => "NF-e"
        };
        var docNumber = doc.Number ?? doc.SourceCode;
        var subject = $"{kindLabel} {docNumber} — {companyName}";
        var amountText = doc.Amount.ToString("C", PtBr);
        var textBody = $"{kindLabel} nº {docNumber} emitida por {companyName}.\nValor: {amountText}"
            + (string.IsNullOrWhiteSpace(doc.AccessKey) ? string.Empty : $"\nChave de acesso: {doc.AccessKey}")
            + (string.IsNullOrWhiteSpace(doc.LinkUrl) ? string.Empty : $"\nConsulta: {doc.LinkUrl}");
        await using (var tx = await db.BeginWriteAsync(caller, ct))
        {
            foreach (var recipient in emails.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var payload = new JsonObject
                {
                    ["documentId"] = doc.Id.ToString(),
                    ["kind"] = doc.Kind,
                    ["number"] = docNumber,
                    ["accessKey"] = doc.AccessKey,
                    ["company"] = companyName,
                    ["customerName"] = doc.CustomerName,
                    ["amount"] = FormatMoney2(doc.Amount),
                    ["subject"] = subject,
                    ["text"] = textBody
                };
                await tx.Sql("""
                    insert into public.email_outbox (id, company_id, to_email, template, payload, status, attempts, send_after, sent_at, created_at)
                    values ($1, $2, $3, 'fiscal_document', $4::jsonb, 'pending', 0, $5, null, $5)
                    """).ExecuteAsync([
                    Guid.CreateVersion7(),
                    caller.CompanyId,
                    recipient,
                    PgSql.Typed(NpgsqlDbType.Jsonb, payload.ToJsonString()),
                    tx.Now
                ], ct);
            }
            await tx.CommitAsync(ct);
        }

        return Results.NoContent();
    }
}
