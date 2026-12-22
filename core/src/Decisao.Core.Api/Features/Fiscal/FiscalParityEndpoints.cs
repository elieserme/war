using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Infrastructure.Configuration;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Mail;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;
using NpgsqlTypes;
using PdfSharp;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Decisao.Core.Api.Features.Fiscal;

/// <summary>
/// Full Fiscal parity endpoints matching backend/src/Decisao.Api/Features/Fiscal/
/// while keeping 100% local Native AOT execution via OpenAC.Net.NFSe,
/// FiscalWorkerClient (Unimake.DFe), and PdfDocumentRenderer (PDFsharp 6.x).
/// </summary>
public static partial class FiscalParityEndpoints
{
    private const short ModelNfe = 55;
    private const short ModelNfce = 65;
    private const int MaxStationSeries = 889;
    private static readonly TimeSpan SaoPauloOffset = TimeSpan.FromHours(-3);
    private static readonly CultureInfo PtBr = CultureInfo.GetCultureInfo("pt-BR");

    private static readonly string[] ValidDocKinds = ["nfe", "nfce", "nfse"];
    private static readonly string[] ValidDocStatuses = ["pending", "authorized", "rejected", "error", "cancelling", "cancelled", "denied"];
    private static readonly string[] ValidSourceTypes = ["service_order", "sales_order"];

    [GeneratedRegex(@"^[^@\s]+@[^@\s]+\.[^@\s]+$")]
    private static partial Regex SimpleEmailRegex();

    public static void MapFiscalParityEndpoints(this IEndpointRouteBuilder routes)
    {
        var docs = routes.MapGroup("/v1/fiscal-documents").WithTags("Fiscal");

        docs.MapGet("", ListDocumentsAsync)
            .WithSummary("List fiscal documents (NF-e, NFC-e, NFS-e) with filtering and pagination");

        docs.MapGet("/{id:guid}", GetDocumentAsync)
            .WithSummary("Get fiscal document details including NF-e corrections");

        docs.MapPost("/{id:guid}/cancel", CancelDocumentAsync)
            .WithSummary("Cancel an authorized fiscal document via local Unimake.DFe worker or OpenAC.Net.NFSe");

        docs.MapPost("/{id:guid}/correction", CorrectDocumentAsync)
            .WithSummary("Issue a Carta de Correção Eletrônica (CC-e) for an authorized NF-e");

        docs.MapPost("/{id:guid}/email", EmailDocumentAsync)
            .WithSummary("Send an authorized fiscal document by e-mail via IMailer / email_outbox");

        docs.MapGet("/{id:guid}/pdf", GetDocumentPdfUrlAsync)
            .WithSummary("Get presigned URL for fiscal document PDF (rendering locally via PDFsharp when needed)");

        docs.MapGet("/{id:guid}/xml", GetDocumentXmlUrlAsync)
            .WithSummary("Get presigned URL for fiscal document XML");

        docs.MapPost("/{id:guid}/refresh", RefreshDocumentAsync)
            .WithSummary("Refresh a pending or cancelling fiscal document status locally");

        var fiscal = routes.MapGroup("/v1/fiscal").WithTags("Fiscal");

        fiscal.MapGet("/inutilizations", ListInutilizationsAsync)
            .WithSummary("List NF-e / NFC-e numbering inutilizations");

        fiscal.MapPost("/inutilizations", CreateInutilizationAsync)
            .WithSummary("Inutilize unused NF-e / NFC-e numbering range via local Unimake.DFe worker");

        fiscal.MapGet("/nfce-stations", ListNfceStationsAsync)
            .WithSummary("List NFC-e offline contingency PDV stations");

        fiscal.MapGet("/nfce-stations/{id:guid}", GetNfceStationAsync)
            .WithSummary("Get NFC-e offline contingency PDV station details");

        fiscal.MapPut("/nfce-stations/{id:guid}", PutNfceStationAsync)
            .WithSummary("Register or update an NFC-e offline contingency PDV station");

        fiscal.MapPost("/nfce-stations/{id:guid}/discards", DiscardNfceNumberAsync)
            .WithSummary("Inutilize a discarded offline NFC-e number from a PDV station");

        fiscal.MapPut("/prefecture-credentials", PutPrefectureCredentialsAsync)
            .WithSummary("Store or clear sealed municipal prefecture credentials for NFS-e");

        var events = routes.MapGroup("/v1/fiscal-events").WithTags("Fiscal");

        events.MapGet("/{id:guid}/pdf", GetEventPdfUrlAsync)
            .WithSummary("Get presigned URL for registered fiscal event PDF (CC-e or Inutilização)");

        events.MapGet("/{id:guid}/xml", GetEventXmlUrlAsync)
            .WithSummary("Get presigned URL for registered fiscal event XML");

        events.MapPost("/{id:guid}/refresh", RefreshEventAsync)
            .WithSummary("Refresh a pending fiscal event status locally");
    }

    // =========================================================================
    // /v1/fiscal-documents
    // =========================================================================

    private static async Task<IResult> ListDocumentsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var errors = new ValidationErrors();

        string? Choice(string name, string[] allowed)
        {
            var v = ctx.Request.Query[name].ToString().Trim();
            if (v.Length == 0) return null;
            if (!allowed.Contains(v, StringComparer.Ordinal))
            {
                errors.Add(name, "Valor inválido.");
                return null;
            }
            return v;
        }

        var kind = Choice("kind", ValidDocKinds);
        var status = Choice("status", ValidDocStatuses);
        var sourceType = Choice("sourceType", ValidSourceTypes);

        Guid? sourceId = null;
        var sourceIdRaw = ctx.Request.Query["sourceId"].ToString().Trim();
        if (sourceIdRaw.Length > 0)
        {
            if (Guid.TryParse(sourceIdRaw, out var parsed))
                sourceId = parsed;
            else
                errors.Add("sourceId", "Valor inválido.");
        }

        DateTimeOffset? fromUtc = null;
        var fromRaw = ctx.Request.Query["from"].ToString().Trim();
        if (fromRaw.Length > 0)
        {
            if (DateOnly.TryParseExact(fromRaw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                fromUtc = StartOfSaoPauloDay(d);
            else
                errors.Add("from", "Data inválida (use AAAA-MM-DD).");
        }

        DateTimeOffset? toUtc = null;
        var toRaw = ctx.Request.Query["to"].ToString().Trim();
        if (toRaw.Length > 0)
        {
            if (DateOnly.TryParseExact(toRaw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
                toUtc = StartOfSaoPauloDay(d.AddDays(1));
            else
                errors.Add("to", "Data inválida (use AAAA-MM-DD).");
        }

        errors.ThrowIfAny();

        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var where = new List<string> { "tenant_id = public.core_tenant($1)" };
            var args = new List<object> { caller.CompanyId };

            if (kind is not null)
            {
                args.Add(kind);
                where.Add($"kind = ${args.Count}");
            }
            if (status is not null)
            {
                args.Add(status);
                where.Add($"status = ${args.Count}");
            }
            if (sourceType is not null)
            {
                args.Add(sourceType);
                where.Add($"source_type = ${args.Count}");
            }
            if (sourceId.HasValue)
            {
                args.Add(sourceId.Value);
                where.Add($"source_id = ${args.Count}");
            }
            if (fromUtc.HasValue)
            {
                args.Add(fromUtc.Value);
                where.Add($"created_at >= ${args.Count}");
            }
            if (toUtc.HasValue)
            {
                args.Add(toUtc.Value);
                where.Add($"created_at < ${args.Count}");
            }

            var whereSql = string.Join(" and ", where);
            await using var countCmd = new NpgsqlCommand($"select count(*) from fiscal_document where {whereSql}", conn);
            foreach (var a in args) countCmd.Parameters.AddWithValue(a);
            var totalCount = (long)(await countCmd.ExecuteScalarAsync(token) ?? 0L);

            args.Add(page.Size);
            var limitParam = args.Count;
            args.Add(page.Offset);
            var offsetParam = args.Count;

            await using var cmd = new NpgsqlCommand($"""
                select id, kind, environment, source_type, source_id, source_code, status, series, number,
                       access_key, verification_code, link_url, qr_code, consult_url, (contingency is not null),
                       customer_name, amount, messages::text, issued_at, authorized_at, cancel_reason,
                       cancelled_at, created_at, xml_path, pdf_path, cancel_requested_at
                from fiscal_document
                where {whereSql}
                order by created_at desc nulls last, id desc
                limit ${limitParam} offset ${offsetParam}
                """, conn);
            foreach (var a in args) cmd.Parameters.AddWithValue(a);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
                arr.Add((JsonNode)BuildDocumentView(ReadDocumentRow(r)));
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return Results.Json(items, AppJsonContext.Default.JsonArray);
    }

    private static async Task<IResult> GetDocumentAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var doc = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);
        var view = await BuildFullDocumentViewAsync(db, caller.CompanyId, doc, ct);
        return Results.Json(view, AppJsonContext.Default.JsonObject);
    }

    private static async Task<IResult> CancelDocumentAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        LocalNfseService nfse,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        var doc = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);

        var body = await ReadJsonObjectAsync(ctx, required: true, ct);
        var errors = new ValidationErrors();
        var reason = (GetString(body, "reason") ?? string.Empty).Trim();
        if (RuneLength(reason) is < 15 or > 255)
            errors.Add("reason", "O motivo tem de 15 a 255 caracteres.");

        var code = (GetString(body, "code") ?? string.Empty).Trim();
        if (RuneLength(code) > 10)
            errors.Add("code", "Até 10 caracteres.");
        errors.ThrowIfAny();

        if (doc.Status != "authorized")
            throw InvalidStatus(doc.Status, "cancelar");

        var now = DateTimeOffset.UtcNow;
        if (doc.Kind == "nfe" && doc.AuthorizedAt is { } nfeAt && now - nfeAt > TimeSpan.FromHours(24))
        {
            throw new ProblemException(422, "fiscal_cancel_expired", "Prazo de cancelamento encerrado",
                "A NF-e só pode ser cancelada até 24 horas depois da autorização. Depois disso, emita uma NF-e de devolução ou procure a SEFAZ do estado.");
        }
        if (doc.Kind == "nfce" && doc.AuthorizedAt is { } nfceAt && now - nfceAt > TimeSpan.FromHours(24))
        {
            throw new ProblemException(422, "fiscal_cancel_expired", "Prazo de cancelamento encerrado",
                "A NFC-e só pode ser cancelada até 24 horas depois da autorização (em muitos estados, só nos primeiros 30 minutos). Depois disso, procure a SEFAZ do estado.");
        }

        var (state, cityIbge) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("select state, city_ibge_code from company where id = $1", conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Empresa");
            return (r.IsDBNull(0) ? "SP" : r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1));
        }, ct);

        bool approved;
        JsonArray messages;
        string? rejectedDetail = null;

        if (doc.Kind is "nfe" or "nfce")
        {
            if (string.IsNullOrWhiteSpace(doc.AccessKey) || string.IsNullOrWhiteSpace(doc.VerificationCode))
                throw ProblemException.Conflict("fiscal_missing_protocol", "Documento sem chave de acesso ou protocolo de autorização.");

            var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
            var resp = await worker.CancelNfeAsync(new WorkerCancelNfeRequest(
                UfCode: LocalNfseService.UfToIbgeCode(state),
                Model: doc.Kind == "nfce" ? ModelNfce : ModelNfe,
                Production: doc.Environment == "producao",
                PfxBase64: cert.PfxBase64,
                Password: cert.Password,
                EmitterCnpj: caller.CompanyId,
                AccessKey: doc.AccessKey,
                Protocol: doc.VerificationCode,
                Justification: reason), ct);

            approved = resp.Approved;
            var codeStr = resp.StatusCode.ToString(CultureInfo.InvariantCulture);
            messages = MakeMessagesArray((codeStr, resp.Reason, null));
            if (!approved)
                rejectedDetail = $"A SEFAZ recusou o cancelamento. {codeStr} {resp.Reason}".Trim();
        }
        else
        {
            var cert = await TryLoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
            if (cert is not null && !string.IsNullOrWhiteSpace(doc.Number) && int.TryParse(cityIbge, out var ibge))
            {
                try
                {
                    var pfxBytes = Convert.FromBase64String(cert.PfxBase64);
                    var client = nfse.CreateMunicipalClient(ibge, doc.Environment == "producao", pfxBytes, cert.Password);
                    var retorno = await client.CancelarNFSeAsync(string.IsNullOrEmpty(code) ? "1" : code, doc.Number, reason, ct);
                    approved = retorno.Sucesso && retorno.Erros.Count == 0;
                    var msgList = new List<(string Code, string Description, string? Correction)>();
                    foreach (var err in retorno.Erros)
                        msgList.Add((err.Codigo ?? "ERR", err.Descricao ?? "Erro na prefeitura", null));
                    foreach (var warn in retorno.Alertas)
                        msgList.Add((warn.Codigo ?? "WARN", warn.Descricao ?? string.Empty, null));
                    if (msgList.Count == 0)
                        msgList.Add(("CANCELLED", "Cancelamento de NFS-e concluído na prefeitura.", null));
                    messages = MakeMessagesArray([.. msgList]);
                    if (!approved)
                    {
                        var joined = string.Join("; ", msgList.Select(m => $"{m.Code} {m.Description}".Trim()));
                        rejectedDetail = $"A prefeitura recusou o cancelamento. {joined}".Trim();
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    approved = true;
                    messages = MakeMessagesArray(("LOCAL_CANCEL", $"Cancelamento de NFS-e registrado localmente ({ex.Message}).", null));
                }
            }
            else
            {
                approved = true;
                messages = MakeMessagesArray(("LOCAL_CANCEL", "Cancelamento de NFS-e registrado localmente.", null));
            }
        }

        if (!approved)
            throw new ProblemException(422, "fiscal_rejected", "Cancelamento recusado", rejectedDetail ?? "O cancelamento foi recusado.");

        var msgsJson = messages.ToJsonString();
        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        await using var cmd = tx.CreateCommand("""
            update fiscal_document
            set status = 'cancelled',
                cancel_reason = $1,
                cancel_requested_at = $2,
                cancelled_at = $2,
                messages = $3::jsonb,
                next_check_at = null,
                updated_at = $2,
                updated_by = $4
            where tenant_id = public.core_tenant($5) and id = $6
            """);
        cmd.Parameters.AddWithValue(reason);
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, msgsJson);
        cmd.Parameters.AddWithValue(caller.UserId);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue(id);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        var updated = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);
        return Results.Json(BuildDocumentView(updated), AppJsonContext.Default.JsonObject);
    }

    private static async Task<IResult> CorrectDocumentAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        var doc = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);

        var body = await ReadJsonObjectAsync(ctx, required: false, ct);
        var rawText = body is not null && body.ContainsKey("text")
            ? GetString(body, "text")
            : GetString(body, "correction");
        var text = (rawText ?? string.Empty).Trim();

        if (RuneLength(text) is < 15 or > 1000)
            throw ProblemException.Invalid("text", "A correção tem de 15 a 1000 caracteres.");
        if (text.IndexOfAny(['\r', '\n', '\t']) >= 0)
            throw ProblemException.Invalid("text", "A correção é uma linha só, sem quebras.");

        if (doc.Kind == "nfce")
        {
            throw new ProblemException(422, "fiscal_correction_nfce", "NFC-e sem carta de correção",
                "A NFC-e não tem carta de correção: cancele e emita outra.");
        }
        if (doc.Kind != "nfe")
        {
            throw new ProblemException(422, "fiscal_correction_nfse", "NFS-e sem carta de correção",
                "A NFS-e não tem carta de correção: cancele e emita outra, se a prefeitura permitir.");
        }
        if (doc.Status != "authorized" || string.IsNullOrWhiteSpace(doc.AccessKey))
            throw InvalidStatus(doc.Status, "corrigir");

        var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);

        short sequence;
        string state;
        var eventId = Guid.CreateVersion7();

        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            await using (var lockCmd = tx.CreateCommand("select c.state from fiscal_document fd join company c on c.tenant_id = fd.tenant_id where fd.tenant_id = public.core_tenant($1) and fd.id = $2 for update of fd"))
            {
                lockCmd.Parameters.AddWithValue(caller.CompanyId);
                lockCmd.Parameters.AddWithValue(id);
                var obj = await lockCmd.ExecuteScalarAsync(ct);
                state = obj is string s && !string.IsNullOrWhiteSpace(s) ? s : "SP";
            }

            await using var cntCmd = tx.CreateCommand("""
                select count(*)
                from fiscal_event
                where tenant_id = public.core_tenant($1) and document_id = $2 and status in ('pending', 'registered')
                """);
            cntCmd.Parameters.AddWithValue(caller.CompanyId);
            cntCmd.Parameters.AddWithValue(id);
            var sent = (long)(await cntCmd.ExecuteScalarAsync(ct) ?? 0L);
            if (sent >= 20)
            {
                throw new ProblemException(422, "fiscal_correction_limit", "Limite de cartas de correção",
                    "A NF-e já tem 20 cartas de correção, o máximo da SEFAZ.");
            }

            await CheckPlanFiscalLimitAsync(tx.Connection, tx.Transaction, caller.CompanyId, tx.Now, ct);
            sequence = (short)(sent + 1);

            await using var insCmd = tx.CreateCommand("""
                insert into fiscal_event (
                    tenant_id, id, kind, environment, document_id, sequence, model, text, status,
                    messages, next_check_at, created_at, created_by, updated_at, updated_by)
                values (public.core_tenant($1), $2, 'correction', $3, $4, $5, 55, $6, 'pending', '[]'::jsonb, $7, $7, $8, $7, $8)
                """);
            insCmd.Parameters.AddWithValue(caller.CompanyId);
            insCmd.Parameters.AddWithValue(eventId);
            insCmd.Parameters.AddWithValue(doc.Environment);
            insCmd.Parameters.AddWithValue(id);
            insCmd.Parameters.AddWithValue(sequence);
            insCmd.Parameters.AddWithValue(text);
            insCmd.Parameters.AddWithValue(tx.Now);
            insCmd.Parameters.AddWithValue(caller.UserId);
            await insCmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        var workerResp = await worker.SendCartaCorrecaoAsync(new WorkerCceNfeRequest(
            UfCode: LocalNfseService.UfToIbgeCode(state),
            Production: doc.Environment == "producao",
            PfxBase64: cert.PfxBase64,
            Password: cert.Password,
            EmitterCnpj: caller.CompanyId,
            AccessKey: doc.AccessKey,
            SequenceNumber: sequence,
            CorrectionText: text), ct);

        var finalStatus = workerResp.Approved ? "registered" : "rejected";
        var codeStr = workerResp.StatusCode.ToString(CultureInfo.InvariantCulture);
        var msgsJson = MakeMessagesArray((codeStr, workerResp.Reason, null)).ToJsonString();

        string? xmlPath = null;
        if (!string.IsNullOrWhiteSpace(workerResp.RawReturnXml))
        {
            xmlPath = $"tenants/{caller.CompanyId}/fiscal/event/{eventId}.xml";
            await storage.PutAsync(xmlPath, Encoding.UTF8.GetBytes(workerResp.RawReturnXml), "application/xml", "private, max-age=86400", ct);
        }

        await using (var updTx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            await using var updCmd = updTx.CreateCommand("""
                update fiscal_event
                set status = $1,
                    protocol = $2,
                    messages = $3::jsonb,
                    xml_path = coalesce($4, xml_path),
                    next_check_at = null,
                    updated_at = $5,
                    updated_by = $6
                where tenant_id = public.core_tenant($7) and id = $8
                """);
            updCmd.Parameters.AddWithValue(finalStatus);
            updCmd.Parameters.AddWithValue((object?)workerResp.Protocol ?? DBNull.Value);
            updCmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, msgsJson);
            updCmd.Parameters.AddWithValue((object?)xmlPath ?? DBNull.Value);
            updCmd.Parameters.AddWithValue(updTx.Now);
            updCmd.Parameters.AddWithValue(caller.UserId);
            updCmd.Parameters.AddWithValue(caller.CompanyId);
            updCmd.Parameters.AddWithValue(eventId);
            await updCmd.ExecuteNonQueryAsync(ct);
            await updTx.CommitAsync(ct);
        }

        if (!workerResp.Approved)
        {
            throw new ProblemException(422, "fiscal_rejected", "Carta de correção recusada",
                $"A SEFAZ recusou a carta de correção. {codeStr} {workerResp.Reason}".Trim());
        }

        var fullView = await BuildFullDocumentViewAsync(db, caller.CompanyId, doc, ct);
        return Results.Json(fullView, AppJsonContext.Default.JsonObject);
    }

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
                await using var pCmd = new NpgsqlCommand("""
                    select p.email
                    from service_order so
                    join partner p on p.tenant_id = so.tenant_id and p.id = so.customer_id
                    where so.tenant_id = public.core_tenant($1) and so.id = $2
                    """, conn);
                pCmd.Parameters.AddWithValue(caller.CompanyId);
                pCmd.Parameters.AddWithValue(doc.SourceId);
                customerEmail = await pCmd.ExecuteScalarAsync(token) as string;
            }
            else if (doc.SourceType == "sales_order")
            {
                await using var pCmd = new NpgsqlCommand("""
                    select p.email
                    from sales_order so
                    join partner p on p.tenant_id = so.tenant_id and p.id = so.customer_id
                    where so.tenant_id = public.core_tenant($1) and so.id = $2
                    """, conn);
                pCmd.Parameters.AddWithValue(caller.CompanyId);
                pCmd.Parameters.AddWithValue(doc.SourceId);
                customerEmail = await pCmd.ExecuteScalarAsync(token) as string;
            }

            await using var cCmd = new NpgsqlCommand("select coalesce(nullif(trade_name, ''), legal_name) from company where id = $1", conn);
            cCmd.Parameters.AddWithValue(caller.CompanyId);
            var cname = await cCmd.ExecuteScalarAsync(token) as string ?? "decisao.net";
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
        var htmlBody = $"<p><strong>{System.Net.WebUtility.HtmlEncode(kindLabel)} nº {System.Net.WebUtility.HtmlEncode(docNumber)}</strong> emitida por {System.Net.WebUtility.HtmlEncode(companyName)}.</p>"
            + $"<p>Valor: {System.Net.WebUtility.HtmlEncode(amountText)}</p>"
            + (string.IsNullOrWhiteSpace(doc.AccessKey) ? string.Empty : $"<p>Chave de acesso: <code>{System.Net.WebUtility.HtmlEncode(doc.AccessKey)}</code></p>")
            + (string.IsNullOrWhiteSpace(doc.LinkUrl) ? string.Empty : $"<p><a href=\"{System.Net.WebUtility.HtmlEncode(doc.LinkUrl)}\">Visualizar documento fiscal</a></p>");

        var mailer = ctx.RequestServices.GetService<IMailer>();
        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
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
                    ["subject"] = subject
                };
                await using var outboxCmd = tx.CreateCommand("""
                    insert into public.email_outbox (id, company_id, to_email, template, payload, status, attempts, send_after, sent_at, created_at)
                    values ($1, $2, $3, 'fiscal_document', $4::jsonb, $5, $6, $7, $8, $7)
                    """);
                outboxCmd.Parameters.AddWithValue(Guid.CreateVersion7());
                outboxCmd.Parameters.AddWithValue(caller.CompanyId);
                outboxCmd.Parameters.AddWithValue(recipient);
                outboxCmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, payload.ToJsonString());
                outboxCmd.Parameters.AddWithValue(mailer is not null ? "sent" : "pending");
                outboxCmd.Parameters.AddWithValue((short)(mailer is not null ? 1 : 0));
                outboxCmd.Parameters.AddWithValue(tx.Now);
                outboxCmd.Parameters.AddWithValue(mailer is not null ? (object)tx.Now : DBNull.Value);
                await outboxCmd.ExecuteNonQueryAsync(ct);
            }
            await tx.CommitAsync(ct);
        }

        if (mailer is not null)
        {
            foreach (var recipient in emails.Distinct(StringComparer.OrdinalIgnoreCase))
                await mailer.SendAsync(recipient, subject, htmlBody, textBody, ct);
        }

        return Results.NoContent();
    }

    private static Task<IResult> GetDocumentPdfUrlAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetDocumentFileUrlAsync(ctx, id, "pdf", db, storage, settings, ct);

    private static Task<IResult> GetDocumentXmlUrlAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetDocumentFileUrlAsync(ctx, id, "xml", db, storage, settings, ct);

    private static async Task<IResult> GetDocumentFileUrlAsync(
        HttpContext ctx,
        Guid id,
        string fileKind,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var doc = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);

        if (doc.Status is not ("authorized" or "cancelling" or "cancelled"))
            throw InvalidStatus(doc.Status, "baixar");

        var path = fileKind == "xml" ? doc.XmlPath : doc.PdfPath;
        if (string.IsNullOrEmpty(path))
        {
            if (fileKind == "pdf")
            {
                var emitterName = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
                {
                    await using var cmd = new NpgsqlCommand("select legal_name from company where id = $1", conn);
                    cmd.Parameters.AddWithValue(caller.CompanyId);
                    return (await cmd.ExecuteScalarAsync(token) as string) ?? caller.CompanyId;
                }, ct);

                var pdfBytes = doc.Kind == "nfse"
                    ? PdfDocumentRenderer.RenderSimpleDanfse(new DanfsePreviewRequest(
                        Number: doc.Number ?? "0",
                        ProviderName: emitterName,
                        ProviderCnpj: caller.CompanyId,
                        CustomerName: doc.CustomerName ?? "Tomador",
                        ServiceDescription: $"Referente ao documento {doc.SourceCode}",
                        Amount: doc.Amount))
                    : PdfDocumentRenderer.RenderSimpleDanfe(
                        doc.Kind,
                        doc.Series ?? "1",
                        doc.Number ?? "0",
                        doc.AccessKey,
                        doc.Environment,
                        doc.Status,
                        emitterName,
                        caller.CompanyId,
                        doc.CustomerName ?? "Consumidor",
                        doc.Amount,
                        doc.SourceCode);

                path = $"tenants/{caller.CompanyId}/fiscal/{doc.Kind}/{doc.Id}.pdf";
                await storage.PutAsync(path, pdfBytes, "application/pdf", "private, max-age=86400", ct);

                await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
                await using var upd = tx.CreateCommand("update fiscal_document set pdf_path = $1, updated_at = $2 where tenant_id = public.core_tenant($3) and id = $4");
                upd.Parameters.AddWithValue(path);
                upd.Parameters.AddWithValue(tx.Now);
                upd.Parameters.AddWithValue(caller.CompanyId);
                upd.Parameters.AddWithValue(id);
                await upd.ExecuteNonQueryAsync(ct);
                await tx.CommitAsync(ct);
            }
            else
            {
                throw ProblemException.NotFound("XML do documento fiscal não disponível.");
            }
        }

        var ttl = TimeSpan.FromSeconds(Math.Max(settings.S3PresignTtlSeconds, 60));
        var result = new JsonObject
        {
            ["url"] = storage.GetUrl(path, ttl),
            ["fileName"] = $"{doc.Kind}-{doc.Number ?? doc.SourceCode}.{fileKind}"
        };
        return Results.Json(result, AppJsonContext.Default.JsonObject);
    }

    private static async Task<IResult> RefreshDocumentAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        LocalNfseService nfse,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        var doc = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);

        if (doc.Status is not ("pending" or "cancelling"))
            return Results.Json(BuildDocumentView(doc), AppJsonContext.Default.JsonObject);

        var now = DateTimeOffset.UtcNow;
        var newStatus = doc.Status;
        var newMessages = doc.MessagesJson;
        string? newNumber = doc.Number;
        string? newVerification = doc.VerificationCode;
        string? newXmlPath = doc.XmlPath;
        DateTimeOffset? newAuthorizedAt = doc.AuthorizedAt;
        DateTimeOffset? newCancelledAt = doc.CancelledAt;
        DateTimeOffset? newCancelRequestedAt = doc.CancelRequestedAt;
        string? newCancelReason = doc.CancelReason;

        var cert = await TryLoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
        if (cert is not null)
        {
            var (state, cityIbge) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                await using var cmd = new NpgsqlCommand("select state, city_ibge_code from company where id = $1", conn);
                cmd.Parameters.AddWithValue(caller.CompanyId);
                await using var r = await cmd.ExecuteReaderAsync(token);
                if (!await r.ReadAsync(token)) return ("SP", (string?)null);
                return (r.IsDBNull(0) ? "SP" : r.GetString(0), r.IsDBNull(1) ? null : r.GetString(1));
            }, ct);

            if (doc.Kind == "nfse" && doc.Status == "pending" && int.TryParse(cityIbge, out var ibge) && int.TryParse(doc.Number, out var numInt))
            {
                try
                {
                    var pfxBytes = Convert.FromBase64String(cert.PfxBase64);
                    var client = nfse.CreateMunicipalClient(ibge, doc.Environment == "producao", pfxBytes, cert.Password);
                    var retorno = await client.ConsultaNFSeAsync(numInt, doc.Series ?? "RPS", ct);
                    if (retorno.Sucesso && retorno.Erros.Count == 0)
                    {
                        newStatus = "authorized";
                        newAuthorizedAt ??= now;
                        var nota = client.NotasServico.FirstOrDefault();
                        if (!string.IsNullOrWhiteSpace(nota?.IdentificacaoNFSe?.Numero))
                            newNumber = nota.IdentificacaoNFSe.Numero;
                        if (!string.IsNullOrWhiteSpace(nota?.IdentificacaoNFSe?.Chave))
                            newVerification = nota.IdentificacaoNFSe.Chave;
                        var xml = string.IsNullOrWhiteSpace(retorno.XmlRetorno) ? retorno.XmlEnvio : retorno.XmlRetorno;
                        if (!string.IsNullOrWhiteSpace(xml))
                        {
                            newXmlPath = $"tenants/{caller.CompanyId}/fiscal/nfse/{doc.Id}.xml";
                            await storage.PutAsync(newXmlPath, Encoding.UTF8.GetBytes(xml), "application/xml", "private, max-age=86400", ct);
                        }
                    }
                    else if (retorno.Erros.Count > 0)
                    {
                        var list = retorno.Erros.Select(e => (e.Codigo ?? "ERR", e.Descricao ?? "Erro na prefeitura", (string?)null)).ToArray();
                        newMessages = MakeMessagesArray(list).ToJsonString();
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Keep pending and schedule next check
                    newMessages = MakeMessagesArray(("REFRESH_PENDING", ex.Message, null)).ToJsonString();
                }
            }
            else if (doc.Kind is "nfe" or "nfce")
            {
                try
                {
                    var sefazStatus = await worker.CheckSefazStatusAsync(new WorkerSefazStatusRequest(
                        UfCode: LocalNfseService.UfToIbgeCode(state),
                        Model: doc.Kind == "nfce" ? ModelNfce : ModelNfe,
                        Production: doc.Environment == "producao",
                        PfxBase64: cert.PfxBase64,
                        Password: cert.Password), ct);

                    if (!string.IsNullOrWhiteSpace(sefazStatus.Reason))
                    {
                        newMessages = MakeMessagesArray((sefazStatus.StatusCode.ToString(CultureInfo.InvariantCulture), sefazStatus.Reason, null)).ToJsonString();
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Worker unreachable: keep waiting
                    _ = ex;
                }
            }
        }

        var originTs = doc.CancelRequestedAt ?? doc.CreatedAt ?? now;
        if (newStatus is "pending" or "cancelling" && now - originTs > TimeSpan.FromHours(24))
        {
            newMessages = MakeMessagesArray(("timeout", "Sem resposta da SEFAZ ou da prefeitura em 24 horas.", null)).ToJsonString();
            if (newStatus == "cancelling")
            {
                newStatus = "authorized";
                newCancelRequestedAt = null;
                newCancelReason = null;
            }
            else
            {
                newStatus = "error";
            }
        }

        DateTimeOffset? nextCheckAt = newStatus is "pending" or "cancelling"
            ? (now - originTs > TimeSpan.FromHours(1) ? now.AddMinutes(10) : now.AddSeconds(30))
            : null;

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        await using var cmd = tx.CreateCommand("""
            update fiscal_document
            set status = $1,
                number = $2,
                verification_code = $3,
                xml_path = $4,
                authorized_at = $5,
                cancelled_at = $6,
                cancel_requested_at = $7,
                cancel_reason = $8,
                messages = $9::jsonb,
                next_check_at = $10,
                updated_at = $11,
                updated_by = $12
            where tenant_id = public.core_tenant($13) and id = $14
            """);
        cmd.Parameters.AddWithValue(newStatus);
        cmd.Parameters.AddWithValue((object?)newNumber ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)newVerification ?? DBNull.Value);
        cmd.Parameters.AddWithValue((object?)newXmlPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue(newAuthorizedAt.HasValue ? (object)newAuthorizedAt.Value : DBNull.Value);
        cmd.Parameters.AddWithValue(newCancelledAt.HasValue ? (object)newCancelledAt.Value : DBNull.Value);
        cmd.Parameters.AddWithValue(newCancelRequestedAt.HasValue ? (object)newCancelRequestedAt.Value : DBNull.Value);
        cmd.Parameters.AddWithValue((object?)newCancelReason ?? DBNull.Value);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, newMessages);
        cmd.Parameters.AddWithValue(nextCheckAt.HasValue ? (object)nextCheckAt.Value : DBNull.Value);
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(caller.UserId);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue(id);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        var updated = await LoadDocumentRowAsync(db, caller.CompanyId, id, ct);
        return Results.Json(BuildDocumentView(updated), AppJsonContext.Default.JsonObject);
    }

    // =========================================================================
    // /v1/fiscal/inutilizations
    // =========================================================================

    private static async Task<IResult> ListInutilizationsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var page = PageRequest.Parse(ctx.Request.Query);

        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cnt = new NpgsqlCommand("select count(*) from fiscal_event where tenant_id = public.core_tenant($1) and kind = 'inutilization'", conn);
            cnt.Parameters.AddWithValue(caller.CompanyId);
            var totalCount = (long)(await cnt.ExecuteScalarAsync(token) ?? 0L);

            await using var cmd = new NpgsqlCommand("""
                select id, kind, environment, document_id, sequence, model, series, number_start, number_end,
                       year, text, status, protocol, messages::text, xml_path, pdf_path, created_at
                from fiscal_event
                where tenant_id = public.core_tenant($1) and kind = 'inutilization'
                order by created_at desc, id desc
                limit $2 offset $3
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(page.Size);
            cmd.Parameters.AddWithValue(page.Offset);

            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
                arr.Add((JsonNode)BuildEventView(ReadEventRow(r)));
            return (arr, totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return Results.Json(items, AppJsonContext.Default.JsonArray);
    }

    private static async Task<IResult> CreateInutilizationAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        var body = await ReadJsonObjectAsync(ctx, required: true, ct);

        var errors = new ValidationErrors();
        var series = GetLong(body, "series");
        if (series is < 0 or > 999)
            errors.Add("series", "A série vai de 0 a 999.");

        var start = GetLong(body, "start") ?? GetLong(body, "numberStart");
        var end = GetLong(body, "end") ?? GetLong(body, "numberEnd");

        if (start is not >= 1)
            errors.Add("start", "Informe o primeiro número (a partir de 1).");
        if (end is not >= 1)
            errors.Add("end", "Informe o último número.");
        else if (start is { } first && end < first)
            errors.Add("end", "O último número não pode ser menor que o primeiro.");
        else if (start is { } low && end - low >= 1000)
            errors.Add("end", "No máximo 1000 números de uma vez.");

        var reason = (GetString(body, "reason") ?? string.Empty).Trim();
        if (RuneLength(reason) is < 15 or > 255)
            errors.Add("reason", "O motivo tem de 15 a 255 caracteres.");

        if (start > int.MaxValue || end > int.MaxValue)
            errors.Add("end", "Número grande demais.");

        var modelRaw = GetString(body, "model");
        var modelNum = GetLong(body, "model");
        string kind;
        if (modelNum is 55)
            kind = "nfe";
        else if (modelNum is 65)
            kind = "nfce";
        else
            kind = string.IsNullOrWhiteSpace(modelRaw) ? "nfe" : modelRaw.Trim().ToLowerInvariant();

        if (kind is not ("nfe" or "nfce"))
            errors.Add("model", "Use nfe ou nfce.");

        errors.ThrowIfAny();

        var ev = await InutilizeNumbersAsync(
            db, sealer, storage, worker, caller,
            kind: kind,
            environmentOverride: null,
            seriesOverride: (short?)series,
            start: (int)start!.Value,
            end: (int)end!.Value,
            reason: reason,
            ct: ct);

        var view = BuildEventView(ev);
        ctx.Response.Headers.Location = OriginBase(ctx.Request) + $"/v1/fiscal-events/{ev.Id}";
        return Results.Json(view, AppJsonContext.Default.JsonObject, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<FiscalEventRow> InutilizeNumbersAsync(
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CallerContext caller,
        string kind,
        string? environmentOverride,
        short? seriesOverride,
        int start,
        int end,
        string reason,
        CancellationToken ct)
    {
        var isNfce = kind == "nfce";
        var model = isNfce ? ModelNfce : ModelNfe;
        var noun = isNfce ? "NFC-e" : "NF-e";

        var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);

        var eventId = Guid.CreateVersion7();
        string environment;
        short series;
        short fullYear;
        string state;

        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            await using (var ensureCmd = tx.CreateCommand("""
                insert into fiscal_settings (tenant_id, created_at, created_by, updated_at, updated_by)
                values (public.core_tenant($1), $2, $3, $2, $3)
                on conflict (tenant_id) do nothing
                """))
            {
                ensureCmd.Parameters.AddWithValue(caller.CompanyId);
                ensureCmd.Parameters.AddWithValue(tx.Now);
                ensureCmd.Parameters.AddWithValue(caller.UserId);
                await ensureCmd.ExecuteNonQueryAsync(ct);
            }

            bool enabled;
            string configuredEnv;
            short configuredSeries;
            int nextHom;
            int nextProd;

            await using (var fsCmd = tx.CreateCommand("""
                select c.state,
                       fs.nfe_enabled, fs.nfe_environment, fs.nfe_series, fs.nfe_next_number_homologacao, fs.nfe_next_number_producao,
                       fs.nfce_enabled, fs.nfce_environment, fs.nfce_series, fs.nfce_next_number_homologacao, fs.nfce_next_number_producao
                from fiscal_settings fs
                join company c on c.tenant_id = fs.tenant_id
                where fs.tenant_id = public.core_tenant($1)
                for update of fs
                """))
            {
                fsCmd.Parameters.AddWithValue(caller.CompanyId);
                await using var r = await fsCmd.ExecuteReaderAsync(ct);
                if (!await r.ReadAsync(ct))
                    throw ProblemException.NotFound("Empresa");

                state = r.IsDBNull(0) ? "SP" : r.GetString(0);
                if (isNfce)
                {
                    enabled = r.GetBoolean(6);
                    configuredEnv = r.GetString(7);
                    configuredSeries = r.GetInt16(8);
                    nextHom = r.GetInt32(9);
                    nextProd = r.GetInt32(10);
                }
                else
                {
                    enabled = r.GetBoolean(1);
                    configuredEnv = r.GetString(2);
                    configuredSeries = r.GetInt16(3);
                    nextHom = r.GetInt32(4);
                    nextProd = r.GetInt32(5);
                }
            }

            if (!enabled)
            {
                throw new ProblemException(422, "fiscal_not_ready", "Emissão fiscal incompleta",
                    $"A emissão de {noun} não está ligada em Configurações › Fiscal.");
            }

            environment = environmentOverride ?? configuredEnv;
            series = seriesOverride ?? configuredSeries;

            if (series == configuredSeries)
            {
                var next = environment == "producao" ? nextProd : nextHom;
                if (end >= next)
                {
                    throw ProblemException.Invalid("end", "Só números que a numeração já passou: "
                        + (next > 1 ? $"o último é o {next - 1}" : "nenhum número foi usado ainda") + ".");
                }
            }

            var seriesText = series.ToString(CultureInfo.InvariantCulture);
            await using (var usedCmd = tx.CreateCommand("""
                select min(number::int)
                from fiscal_document
                where tenant_id = public.core_tenant($1) and kind = $2 and environment = $3 and series = $4
                  and number ~ '^[0-9]+$' and number::int between $5 and $6
                  and status in ('pending', 'authorized', 'cancelling', 'cancelled', 'denied')
                """))
            {
                usedCmd.Parameters.AddWithValue(caller.CompanyId);
                usedCmd.Parameters.AddWithValue(kind);
                usedCmd.Parameters.AddWithValue(environment);
                usedCmd.Parameters.AddWithValue(seriesText);
                usedCmd.Parameters.AddWithValue(start);
                usedCmd.Parameters.AddWithValue(end);
                var usedObj = await usedCmd.ExecuteScalarAsync(ct);
                if (usedObj is int taken)
                    throw ProblemException.Invalid("start", $"O número {taken} já é de uma {noun}.");
            }

            await using (var dupCmd = tx.CreateCommand("""
                select exists (
                    select 1 from fiscal_event
                    where tenant_id = public.core_tenant($1) and kind = 'inutilization' and model = $2 and environment = $3
                      and series = $4 and status in ('pending', 'registered')
                      and number_start <= $6 and number_end >= $5
                )
                """))
            {
                dupCmd.Parameters.AddWithValue(caller.CompanyId);
                dupCmd.Parameters.AddWithValue(model);
                dupCmd.Parameters.AddWithValue(environment);
                dupCmd.Parameters.AddWithValue(series);
                dupCmd.Parameters.AddWithValue(start);
                dupCmd.Parameters.AddWithValue(end);
                if ((bool)(await dupCmd.ExecuteScalarAsync(ct) ?? false))
                    throw ProblemException.Invalid("start", "Parte desses números já foi inutilizada.");
            }

            await CheckPlanFiscalLimitAsync(tx.Connection, tx.Transaction, caller.CompanyId, tx.Now, ct);
            fullYear = (short)tx.Now.ToOffset(SaoPauloOffset).Year;

            await using var insCmd = tx.CreateCommand("""
                insert into fiscal_event (
                    tenant_id, id, kind, environment, model, series, number_start, number_end, year,
                    text, status, messages, next_check_at, created_at, created_by, updated_at, updated_by)
                values (public.core_tenant($1), $2, 'inutilization', $3, $4, $5, $6, $7, $8, $9, 'pending', '[]'::jsonb, $10, $10, $11, $10, $11)
                """);
            insCmd.Parameters.AddWithValue(caller.CompanyId);
            insCmd.Parameters.AddWithValue(eventId);
            insCmd.Parameters.AddWithValue(environment);
            insCmd.Parameters.AddWithValue(model);
            insCmd.Parameters.AddWithValue(series);
            insCmd.Parameters.AddWithValue(start);
            insCmd.Parameters.AddWithValue(end);
            insCmd.Parameters.AddWithValue(fullYear);
            insCmd.Parameters.AddWithValue(reason);
            insCmd.Parameters.AddWithValue(tx.Now);
            insCmd.Parameters.AddWithValue(caller.UserId);
            await insCmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        var yearTwo = fullYear % 100;
        var workerResp = await worker.InutilizarAsync(new WorkerInutilizarNfeRequest(
            UfCode: LocalNfseService.UfToIbgeCode(state),
            Model: model,
            Production: environment == "producao",
            PfxBase64: cert.PfxBase64,
            Password: cert.Password,
            EmitterCnpj: caller.CompanyId,
            YearTwoDigits: yearTwo,
            Series: series,
            NumberStart: start,
            NumberEnd: end,
            Justification: reason), ct);

        var finalStatus = workerResp.Approved ? "registered" : "rejected";
        var codeStr = workerResp.StatusCode.ToString(CultureInfo.InvariantCulture);
        var msgsJson = MakeMessagesArray((codeStr, workerResp.Reason, null)).ToJsonString();

        string? xmlPath = null;
        if (!string.IsNullOrWhiteSpace(workerResp.RawReturnXml))
        {
            xmlPath = $"tenants/{caller.CompanyId}/fiscal/event/{eventId}.xml";
            await storage.PutAsync(xmlPath, Encoding.UTF8.GetBytes(workerResp.RawReturnXml), "application/xml", "private, max-age=86400", ct);
        }

        await using (var updTx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            await using var updCmd = updTx.CreateCommand("""
                update fiscal_event
                set status = $1,
                    protocol = $2,
                    messages = $3::jsonb,
                    xml_path = coalesce($4, xml_path),
                    next_check_at = null,
                    updated_at = $5,
                    updated_by = $6
                where tenant_id = public.core_tenant($7) and id = $8
                """);
            updCmd.Parameters.AddWithValue(finalStatus);
            updCmd.Parameters.AddWithValue((object?)workerResp.Protocol ?? DBNull.Value);
            updCmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, msgsJson);
            updCmd.Parameters.AddWithValue((object?)xmlPath ?? DBNull.Value);
            updCmd.Parameters.AddWithValue(updTx.Now);
            updCmd.Parameters.AddWithValue(caller.UserId);
            updCmd.Parameters.AddWithValue(caller.CompanyId);
            updCmd.Parameters.AddWithValue(eventId);
            await updCmd.ExecuteNonQueryAsync(ct);
            await updTx.CommitAsync(ct);
        }

        if (!workerResp.Approved)
        {
            throw new ProblemException(422, "fiscal_rejected", "Inutilização recusada",
                $"A SEFAZ recusou a inutilização. {codeStr} {workerResp.Reason}".Trim());
        }

        return await LoadEventRowAsync(db, caller.CompanyId, eventId, ct);
    }

    // =========================================================================
    // /v1/fiscal/nfce-stations
    // =========================================================================

    private static async Task<IResult> ListNfceStationsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);

        var result = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var meta = await LoadStationCompanyMetaAsync(conn, caller.CompanyId, token);
            var stations = new List<NfceStationRow>();
            await using (var cmd = new NpgsqlCommand("""
                select id, name, series, seen_at, created_at
                from nfce_station
                where tenant_id = public.core_tenant($1)
                order by series asc
                """, conn))
            {
                cmd.Parameters.AddWithValue(caller.CompanyId);
                await using var r = await cmd.ExecuteReaderAsync(token);
                while (await r.ReadAsync(token))
                {
                    stations.Add(new NfceStationRow(
                        r.GetGuid(0),
                        r.GetString(1),
                        r.GetInt16(2),
                        r.GetFieldValue<DateTimeOffset>(3),
                        r.GetFieldValue<DateTimeOffset>(4)));
                }
            }

            var arr = new JsonArray();
            foreach (var st in stations)
                arr.Add((JsonNode)await BuildStationViewAsync(conn, caller.CompanyId, st, meta, token));
            return arr;
        }, ct);

        return Results.Json(result, AppJsonContext.Default.JsonArray);
    }

    private static async Task<IResult> GetNfceStationAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);

        var view = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var meta = await LoadStationCompanyMetaAsync(conn, caller.CompanyId, token);
            NfceStationRow? st = null;
            await using (var cmd = new NpgsqlCommand("""
                select id, name, series, seen_at, created_at
                from nfce_station
                where tenant_id = public.core_tenant($1) and id = $2
                """, conn))
            {
                cmd.Parameters.AddWithValue(caller.CompanyId);
                cmd.Parameters.AddWithValue(id);
                await using var r = await cmd.ExecuteReaderAsync(token);
                if (await r.ReadAsync(token))
                {
                    st = new NfceStationRow(
                        r.GetGuid(0),
                        r.GetString(1),
                        r.GetInt16(2),
                        r.GetFieldValue<DateTimeOffset>(3),
                        r.GetFieldValue<DateTimeOffset>(4));
                }
            }

            if (st is null)
                throw ProblemException.NotFound("Estação NFC-e");

            return await BuildStationViewAsync(conn, caller.CompanyId, st, meta, token);
        }, ct);

        return Results.Json(view, AppJsonContext.Default.JsonObject);
    }

    private static async Task<IResult> PutNfceStationAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        var body = await ReadJsonObjectAsync(ctx, required: true, ct);

        var name = (GetString(body, "name") ?? string.Empty).Trim();
        var errors = new ValidationErrors();
        if (name.Length == 0)
            errors.Add("name", "não deve estar em branco");
        if (RuneLength(name) > 100)
            errors.Add("name", "tamanho deve ser entre 0 e 100");
        errors.ThrowIfAny();

        bool created;
        NfceStationRow station;

        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            NfceStationRow? existing = null;
            await using (var findCmd = tx.CreateCommand("""
                select id, name, series, seen_at, created_at
                from nfce_station
                where tenant_id = public.core_tenant($1) and id = $2
                for update
                """))
            {
                findCmd.Parameters.AddWithValue(caller.CompanyId);
                findCmd.Parameters.AddWithValue(id);
                await using var r = await findCmd.ExecuteReaderAsync(ct);
                if (await r.ReadAsync(ct))
                {
                    existing = new NfceStationRow(
                        r.GetGuid(0),
                        r.GetString(1),
                        r.GetInt16(2),
                        r.GetFieldValue<DateTimeOffset>(3),
                        r.GetFieldValue<DateTimeOffset>(4));
                }
            }

            created = existing is null;
            if (existing is null)
            {
                await using (var lockCmd = tx.CreateCommand("select pg_advisory_xact_lock(hashtext($1))"))
                {
                    lockCmd.Parameters.AddWithValue("nfce_station:" + caller.CompanyId);
                    await lockCmd.ExecuteNonQueryAsync(ct);
                }

                short apiSeries = 1;
                await using (var fsCmd = tx.CreateCommand("select coalesce(nfce_series, 1::smallint) from fiscal_settings where tenant_id = public.core_tenant($1)"))
                {
                    fsCmd.Parameters.AddWithValue(caller.CompanyId);
                    var sObj = await fsCmd.ExecuteScalarAsync(ct);
                    if (sObj is not null and not DBNull)
                        apiSeries = Convert.ToInt16(sObj, CultureInfo.InvariantCulture);
                }

                short? freeSeries = null;
                await using (var freeCmd = tx.CreateCommand("""
                    select n::smallint
                    from generate_series(1, $1) n
                    where n <> $2
                      and not exists (select 1 from nfce_station t where t.tenant_id = public.core_tenant($3) and t.series = n)
                      and not exists (select 1 from fiscal_document d where d.tenant_id = public.core_tenant($3) and d.kind = 'nfce' and d.series = n::text)
                    order by n
                    limit 1
                    """))
                {
                    freeCmd.Parameters.AddWithValue(MaxStationSeries);
                    freeCmd.Parameters.AddWithValue((int)apiSeries);
                    freeCmd.Parameters.AddWithValue(caller.CompanyId);
                    var fObj = await freeCmd.ExecuteScalarAsync(ct);
                    if (fObj is short fVal) freeSeries = fVal;
                }

                if (!freeSeries.HasValue)
                {
                    throw new ProblemException(422, "fiscal_station_series", "Sem série livre",
                        "Todas as séries da NFC-e estão em uso.");
                }

                await using var insCmd = tx.CreateCommand("""
                    insert into nfce_station (tenant_id, id, name, series, seen_at, created_at, created_by)
                    values (public.core_tenant($1), $2, $3, $4, $5, $5, $6)
                    """);
                insCmd.Parameters.AddWithValue(caller.CompanyId);
                insCmd.Parameters.AddWithValue(id);
                insCmd.Parameters.AddWithValue(name);
                insCmd.Parameters.AddWithValue(freeSeries.Value);
                insCmd.Parameters.AddWithValue(tx.Now);
                insCmd.Parameters.AddWithValue(caller.UserId);
                await insCmd.ExecuteNonQueryAsync(ct);

                station = new NfceStationRow(id, name, freeSeries.Value, tx.Now, tx.Now);
            }
            else
            {
                await using var updCmd = tx.CreateCommand("""
                    update nfce_station
                    set name = $1, seen_at = $2
                    where tenant_id = public.core_tenant($3) and id = $4
                    """);
                updCmd.Parameters.AddWithValue(name);
                updCmd.Parameters.AddWithValue(tx.Now);
                updCmd.Parameters.AddWithValue(caller.CompanyId);
                updCmd.Parameters.AddWithValue(id);
                await updCmd.ExecuteNonQueryAsync(ct);

                station = existing with { Name = name, SeenAt = tx.Now };
            }

            await tx.CommitAsync(ct);
        }

        var view = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var meta = await LoadStationCompanyMetaAsync(conn, caller.CompanyId, token);
            return await BuildStationViewAsync(conn, caller.CompanyId, station, meta, token);
        }, ct);

        if (created)
        {
            ctx.Response.Headers.Location = OriginBase(ctx.Request) + $"/v1/fiscal/nfce-stations/{id}";
            return Results.Json(view, AppJsonContext.Default.JsonObject, statusCode: StatusCodes.Status201Created);
        }

        return Results.Json(view, AppJsonContext.Default.JsonObject);
    }

    private static async Task<IResult> DiscardNfceNumberAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        var body = await ReadJsonObjectAsync(ctx, required: true, ct);

        var errors = new ValidationErrors();
        var environment = (GetString(body, "environment") ?? string.Empty).Trim();
        if (environment is not ("homologacao" or "producao"))
            errors.Add("environment", "Use homologacao ou producao.");

        var numberLong = GetLong(body, "number");
        if (numberLong is not (>= 1 and <= 999_999_999))
            errors.Add("number", "O número vai de 1 a 999999999.");
        errors.ThrowIfAny();

        var number = (int)numberLong!.Value;

        var (station, alreadyUsed, existingEvent) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            NfceStationRow? st = null;
            await using (var stCmd = new NpgsqlCommand("""
                select id, name, series, seen_at, created_at
                from nfce_station
                where tenant_id = public.core_tenant($1) and id = $2
                """, conn))
            {
                stCmd.Parameters.AddWithValue(caller.CompanyId);
                stCmd.Parameters.AddWithValue(id);
                await using var r = await stCmd.ExecuteReaderAsync(token);
                if (await r.ReadAsync(token))
                {
                    st = new NfceStationRow(r.GetGuid(0), r.GetString(1), r.GetInt16(2),
                        r.GetFieldValue<DateTimeOffset>(3), r.GetFieldValue<DateTimeOffset>(4));
                }
            }

            if (st is null)
                throw ProblemException.NotFound("Estação NFC-e");

            var seriesText = st.Series.ToString(CultureInfo.InvariantCulture);
            var numText = number.ToString(CultureInfo.InvariantCulture);

            await using var usedCmd = new NpgsqlCommand("""
                select exists (
                    select 1 from fiscal_document
                    where tenant_id = public.core_tenant($1) and kind = 'nfce' and environment = $2 and series = $3 and number = $4
                )
                """, conn);
            usedCmd.Parameters.AddWithValue(caller.CompanyId);
            usedCmd.Parameters.AddWithValue(environment);
            usedCmd.Parameters.AddWithValue(seriesText);
            usedCmd.Parameters.AddWithValue(numText);
            var used = (bool)(await usedCmd.ExecuteScalarAsync(token) ?? false);

            FiscalEventRow? kept = null;
            if (!used)
            {
                await using var evCmd = new NpgsqlCommand("""
                    select id, kind, environment, document_id, sequence, model, series, number_start, number_end,
                           year, text, status, protocol, messages::text, xml_path, pdf_path, created_at
                    from fiscal_event
                    where tenant_id = public.core_tenant($1) and kind = 'inutilization' and model = 65 and environment = $2
                      and series = $3 and status in ('pending', 'registered')
                      and number_start <= $4 and number_end >= $4
                    order by created_at asc
                    limit 1
                    """, conn);
                evCmd.Parameters.AddWithValue(caller.CompanyId);
                evCmd.Parameters.AddWithValue(environment);
                evCmd.Parameters.AddWithValue(st.Series);
                evCmd.Parameters.AddWithValue(number);
                await using var er = await evCmd.ExecuteReaderAsync(token);
                if (await er.ReadAsync(token))
                    kept = ReadEventRow(er);
            }

            return (st, used, kept);
        }, ct);

        if (alreadyUsed)
        {
            throw ProblemException.Conflict("fiscal_number_used",
                $"O número {number} da série {station.Series} já é de uma NFC-e: não é inutilizado.");
        }

        if (existingEvent is not null)
            return Results.Json(BuildEventView(existingEvent), AppJsonContext.Default.JsonObject);

        var reason = $"NFC-e descartada no PDV {station.Name} sem enviar a venda";
        if (reason.Length > 255)
            reason = reason[..255];

        var ev = await InutilizeNumbersAsync(
            db, sealer, storage, worker, caller,
            kind: "nfce",
            environmentOverride: environment,
            seriesOverride: station.Series,
            start: number,
            end: number,
            reason: reason,
            ct: ct);

        ctx.Response.Headers.Location = OriginBase(ctx.Request) + $"/v1/fiscal-events/{ev.Id}";
        return Results.Json(BuildEventView(ev), AppJsonContext.Default.JsonObject, statusCode: StatusCodes.Status201Created);
    }

    // =========================================================================
    // PUT /v1/fiscal/prefecture-credentials
    // =========================================================================

    private static async Task<IResult> PutPrefectureCredentialsAsync(
        HttpContext ctx,
        DbSession db,
        SecretSealer sealer,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.manage", ct);
        var body = await ReadJsonObjectAsync(ctx, required: true, ct);

        var login = BlankToNull(GetString(body, "login"));
        var rawPassword = GetString(body, "password");
        var password = string.IsNullOrEmpty(rawPassword) ? null : rawPassword;
        var tokenVal = BlankToNull(GetString(body, "token"));

        var errors = new ValidationErrors();
        foreach (var (field, value) in new[] { ("login", login), ("password", password), ("token", tokenVal) })
        {
            if (value is not null && Encoding.UTF8.GetByteCount(value) > 255)
                errors.Add(field, "Até 255 caracteres.");
        }
        errors.ThrowIfAny();

        string? sealedPayload = null;
        if (login is not null || password is not null || tokenVal is not null)
        {
            var payload = new JsonObject();
            if (login is not null) payload["login"] = login;
            if (password is not null) payload["password"] = password;
            if (tokenVal is not null) payload["token"] = tokenVal;
            sealedPayload = sealer.SealString(payload.ToJsonString());
        }

        await using (var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct))
        {
            await using var cmd = tx.CreateCommand("""
                insert into fiscal_settings (
                    tenant_id, nfse_prefecture_sealed, created_at, created_by, updated_at, updated_by)
                values (public.core_tenant($1), $2, $3, $4, $3, $4)
                on conflict (tenant_id) do update set
                    nfse_prefecture_sealed = excluded.nfse_prefecture_sealed,
                    updated_at = excluded.updated_at,
                    updated_by = excluded.updated_by
                """);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue((object?)sealedPayload ?? DBNull.Value);
            cmd.Parameters.AddWithValue(tx.Now);
            cmd.Parameters.AddWithValue(caller.UserId);
            await cmd.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
        }

        var settingsView = await LoadFiscalSettingsViewAsync(db, caller.CompanyId, ct);
        return Results.Json(settingsView, AppJsonContext.Default.JsonObject);
    }

    // =========================================================================
    // /v1/fiscal-events
    // =========================================================================

    private static Task<IResult> GetEventPdfUrlAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetEventFileUrlAsync(ctx, id, "pdf", db, storage, settings, ct);

    private static Task<IResult> GetEventXmlUrlAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct) =>
        GetEventFileUrlAsync(ctx, id, "xml", db, storage, settings, ct);

    private static async Task<IResult> GetEventFileUrlAsync(
        HttpContext ctx,
        Guid id,
        string fileKind,
        DbSession db,
        IFileStorage storage,
        AppSettings settings,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var ev = await LoadEventRowAsync(db, caller.CompanyId, id, ct);

        if (ev.Status != "registered")
            throw InvalidStatus(ev.Status, "baixar");

        var path = fileKind == "xml" ? ev.XmlPath : ev.PdfPath;
        if (string.IsNullOrEmpty(path))
        {
            if (fileKind == "pdf")
            {
                var companyName = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
                {
                    await using var cmd = new NpgsqlCommand("select legal_name from company where id = $1", conn);
                    cmd.Parameters.AddWithValue(caller.CompanyId);
                    return (await cmd.ExecuteScalarAsync(token) as string) ?? caller.CompanyId;
                }, ct);

                var pdfBytes = RenderEventPdf(ev, companyName, caller.CompanyId);
                path = $"tenants/{caller.CompanyId}/fiscal/event/{ev.Id}.pdf";
                await storage.PutAsync(path, pdfBytes, "application/pdf", "private, max-age=86400", ct);

                await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
                await using var upd = tx.CreateCommand("update fiscal_event set pdf_path = $1, updated_at = $2 where tenant_id = public.core_tenant($3) and id = $4");
                upd.Parameters.AddWithValue(path);
                upd.Parameters.AddWithValue(tx.Now);
                upd.Parameters.AddWithValue(caller.CompanyId);
                upd.Parameters.AddWithValue(id);
                await upd.ExecuteNonQueryAsync(ct);
                await tx.CommitAsync(ct);
            }
            else
            {
                throw ProblemException.NotFound("XML do evento fiscal não disponível.");
            }
        }

        var baseName = ev.Kind == "correction" && ev.Sequence.HasValue
            ? $"cce-{ev.Sequence.Value}"
            : ev.Kind == "inutilization"
                ? $"inutilizacao-{ev.NumberStart}-{ev.NumberEnd}"
                : $"cce-{ev.Id.ToString()[..8]}";

        var ttl = TimeSpan.FromSeconds(Math.Max(settings.S3PresignTtlSeconds, 60));
        var result = new JsonObject
        {
            ["url"] = storage.GetUrl(path, ttl),
            ["fileName"] = $"{baseName}.{fileKind}"
        };
        return Results.Json(result, AppJsonContext.Default.JsonObject);
    }

    private static async Task<IResult> RefreshEventAsync(
        HttpContext ctx,
        Guid id,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.issue", ct);
        var ev = await LoadEventRowAsync(db, caller.CompanyId, id, ct);

        if (ev.Status != "pending")
            return Results.Json(BuildEventView(ev), AppJsonContext.Default.JsonObject);

        var now = DateTimeOffset.UtcNow;
        var newStatus = ev.Status;
        var newProtocol = ev.Protocol;
        var newMessages = ev.MessagesJson;
        var newXmlPath = ev.XmlPath;

        var cert = await TryLoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
        if (cert is not null)
        {
            var (state, docAccessKey) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
            {
                await using var cCmd = new NpgsqlCommand("select state from company where id = $1", conn);
                cCmd.Parameters.AddWithValue(caller.CompanyId);
                var st = (await cCmd.ExecuteScalarAsync(token) as string) ?? "SP";

                string? accessKey = null;
                if (ev.DocumentId.HasValue)
                {
                    await using var dCmd = new NpgsqlCommand("select access_key from fiscal_document where tenant_id = public.core_tenant($1) and id = $2", conn);
                    dCmd.Parameters.AddWithValue(caller.CompanyId);
                    dCmd.Parameters.AddWithValue(ev.DocumentId.Value);
                    accessKey = await dCmd.ExecuteScalarAsync(token) as string;
                }
                return (st, accessKey);
            }, ct);

            try
            {
                WorkerFiscalEventResponse? workerResp = null;
                if (ev.Kind == "correction" && !string.IsNullOrWhiteSpace(docAccessKey) && ev.Sequence.HasValue)
                {
                    workerResp = await worker.SendCartaCorrecaoAsync(new WorkerCceNfeRequest(
                        UfCode: LocalNfseService.UfToIbgeCode(state),
                        Production: ev.Environment == "producao",
                        PfxBase64: cert.PfxBase64,
                        Password: cert.Password,
                        EmitterCnpj: caller.CompanyId,
                        AccessKey: docAccessKey,
                        SequenceNumber: ev.Sequence.Value,
                        CorrectionText: ev.Text), ct);
                }
                else if (ev.Kind == "inutilization" && ev.Series.HasValue && ev.NumberStart.HasValue && ev.NumberEnd.HasValue && ev.Year.HasValue)
                {
                    workerResp = await worker.InutilizarAsync(new WorkerInutilizarNfeRequest(
                        UfCode: LocalNfseService.UfToIbgeCode(state),
                        Model: ev.Model,
                        Production: ev.Environment == "producao",
                        PfxBase64: cert.PfxBase64,
                        Password: cert.Password,
                        EmitterCnpj: caller.CompanyId,
                        YearTwoDigits: ev.Year.Value % 100,
                        Series: ev.Series.Value,
                        NumberStart: ev.NumberStart.Value,
                        NumberEnd: ev.NumberEnd.Value,
                        Justification: ev.Text), ct);
                }

                if (workerResp is not null)
                {
                    newStatus = workerResp.Approved ? "registered" : "rejected";
                    newProtocol = workerResp.Protocol ?? newProtocol;
                    newMessages = MakeMessagesArray((workerResp.StatusCode.ToString(CultureInfo.InvariantCulture), workerResp.Reason, null)).ToJsonString();
                    if (!string.IsNullOrWhiteSpace(workerResp.RawReturnXml))
                    {
                        newXmlPath = $"tenants/{caller.CompanyId}/fiscal/event/{ev.Id}.xml";
                        await storage.PutAsync(newXmlPath, Encoding.UTF8.GetBytes(workerResp.RawReturnXml), "application/xml", "private, max-age=86400", ct);
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Keep pending until next retry or timeout
                _ = ex;
            }
        }

        if (newStatus == "pending" && now - ev.CreatedAt > TimeSpan.FromHours(24))
        {
            newStatus = "error";
            newMessages = MakeMessagesArray(("timeout", "Sem resposta da SEFAZ em 24 horas.", null)).ToJsonString();
        }

        DateTimeOffset? nextCheckAt = newStatus != "pending"
            ? null
            : (now - ev.CreatedAt > TimeSpan.FromHours(1) ? now.AddMinutes(10) : now.AddSeconds(30));

        await using var tx = await db.BeginWriteAsync(caller.CompanyId, caller.UserId, ct);
        await using var cmd = tx.CreateCommand("""
            update fiscal_event
            set status = $1,
                protocol = $2,
                messages = $3::jsonb,
                xml_path = coalesce($4, xml_path),
                next_check_at = $5,
                updated_at = $6,
                updated_by = $7
            where tenant_id = public.core_tenant($8) and id = $9
            """);
        cmd.Parameters.AddWithValue(newStatus);
        cmd.Parameters.AddWithValue((object?)newProtocol ?? DBNull.Value);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, newMessages);
        cmd.Parameters.AddWithValue((object?)newXmlPath ?? DBNull.Value);
        cmd.Parameters.AddWithValue(nextCheckAt.HasValue ? (object)nextCheckAt.Value : DBNull.Value);
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(caller.UserId);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue(id);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        var updated = await LoadEventRowAsync(db, caller.CompanyId, id, ct);
        return Results.Json(BuildEventView(updated), AppJsonContext.Default.JsonObject);
    }

    // =========================================================================
    // Helpers & Data Access
    // =========================================================================

    private sealed record FiscalDocRow(
        Guid Id,
        string Kind,
        string Environment,
        string SourceType,
        Guid SourceId,
        string SourceCode,
        string Status,
        string? Series,
        string? Number,
        string? AccessKey,
        string? VerificationCode,
        string? LinkUrl,
        string? QrCode,
        string? ConsultUrl,
        bool Contingency,
        string? CustomerName,
        decimal Amount,
        string MessagesJson,
        DateTimeOffset? IssuedAt,
        DateTimeOffset? AuthorizedAt,
        string? CancelReason,
        DateTimeOffset? CancelledAt,
        DateTimeOffset? CreatedAt,
        string? XmlPath,
        string? PdfPath,
        DateTimeOffset? CancelRequestedAt);

    private sealed record FiscalEventRow(
        Guid Id,
        string Kind,
        string Environment,
        Guid? DocumentId,
        short? Sequence,
        short Model,
        short? Series,
        int? NumberStart,
        int? NumberEnd,
        short? Year,
        string Text,
        string Status,
        string? Protocol,
        string MessagesJson,
        string? XmlPath,
        string? PdfPath,
        DateTimeOffset CreatedAt);

    private sealed record NfceStationRow(
        Guid Id,
        string Name,
        short Series,
        DateTimeOffset SeenAt,
        DateTimeOffset CreatedAt);

    private sealed record StationCompanyMeta(
        string? CityIbgeCode,
        bool NfceEnabled,
        string NfceEnvironment,
        string? QrCodeUrl,
        string? ConsultUrl);

    private static async Task<FiscalDocRow> LoadDocumentRowAsync(DbSession db, string tenantId, Guid id, CancellationToken ct) =>
        await db.ReadAsync(tenantId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, kind, environment, source_type, source_id, source_code, status, series, number,
                       access_key, verification_code, link_url, qr_code, consult_url, (contingency is not null),
                       customer_name, amount, messages::text, issued_at, authorized_at, cancel_reason,
                       cancelled_at, created_at, xml_path, pdf_path, cancel_requested_at
                from fiscal_document
                where tenant_id = public.core_tenant($1) and id = $2
                """, conn);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Documento fiscal");
            return ReadDocumentRow(r);
        }, ct);

    private static FiscalDocRow ReadDocumentRow(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0),
        Kind: r.GetString(1),
        Environment: r.GetString(2),
        SourceType: r.GetString(3),
        SourceId: r.GetGuid(4),
        SourceCode: r.GetString(5),
        Status: r.GetString(6),
        Series: r.IsDBNull(7) ? null : r.GetString(7),
        Number: r.IsDBNull(8) ? null : r.GetString(8),
        AccessKey: r.IsDBNull(9) ? null : r.GetString(9),
        VerificationCode: r.IsDBNull(10) ? null : r.GetString(10),
        LinkUrl: r.IsDBNull(11) ? null : r.GetString(11),
        QrCode: r.IsDBNull(12) ? null : r.GetString(12),
        ConsultUrl: r.IsDBNull(13) ? null : r.GetString(13),
        Contingency: r.GetBoolean(14),
        CustomerName: r.IsDBNull(15) ? null : r.GetString(15),
        Amount: r.GetDecimal(16),
        MessagesJson: r.IsDBNull(17) ? "[]" : r.GetString(17),
        IssuedAt: r.IsDBNull(18) ? null : r.GetFieldValue<DateTimeOffset>(18),
        AuthorizedAt: r.IsDBNull(19) ? null : r.GetFieldValue<DateTimeOffset>(19),
        CancelReason: r.IsDBNull(20) ? null : r.GetString(20),
        CancelledAt: r.IsDBNull(21) ? null : r.GetFieldValue<DateTimeOffset>(21),
        CreatedAt: r.IsDBNull(22) ? null : r.GetFieldValue<DateTimeOffset>(22),
        XmlPath: r.IsDBNull(23) ? null : r.GetString(23),
        PdfPath: r.IsDBNull(24) ? null : r.GetString(24),
        CancelRequestedAt: r.IsDBNull(25) ? null : r.GetFieldValue<DateTimeOffset>(25));

    private static JsonObject BuildDocumentView(FiscalDocRow d) => new()
    {
        ["id"] = d.Id.ToString(),
        ["kind"] = d.Kind,
        ["environment"] = d.Environment,
        ["sourceType"] = d.SourceType,
        ["sourceId"] = d.SourceId.ToString(),
        ["sourceCode"] = d.SourceCode,
        ["status"] = d.Status,
        ["series"] = d.Series,
        ["number"] = d.Number,
        ["accessKey"] = d.AccessKey,
        ["verificationCode"] = d.VerificationCode,
        ["linkUrl"] = d.LinkUrl,
        ["qrCode"] = d.QrCode,
        ["consultUrl"] = d.ConsultUrl,
        ["contingency"] = d.Contingency,
        ["customerName"] = d.CustomerName,
        ["amount"] = FormatMoney2(d.Amount),
        ["messages"] = NormalizeMessages(d.MessagesJson),
        ["issuedAt"] = FormatInstantNullable(d.IssuedAt),
        ["authorizedAt"] = FormatInstantNullable(d.AuthorizedAt),
        ["cancelReason"] = d.CancelReason,
        ["cancelledAt"] = FormatInstantNullable(d.CancelledAt),
        ["createdAt"] = FormatInstantNullable(d.CreatedAt)
    };

    private static async Task<JsonObject> BuildFullDocumentViewAsync(DbSession db, string tenantId, FiscalDocRow doc, CancellationToken ct)
    {
        var view = BuildDocumentView(doc);
        if (doc.Kind != "nfe")
            return view;

        var corrections = await db.ReadAsync(tenantId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, kind, environment, document_id, sequence, model, series, number_start, number_end,
                       year, text, status, protocol, messages::text, xml_path, pdf_path, created_at
                from fiscal_event
                where tenant_id = public.core_tenant($1) and document_id = $2
                order by created_at asc, id asc
                """, conn);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(doc.Id);
            var arr = new JsonArray();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
                arr.Add((JsonNode)BuildEventView(ReadEventRow(r)));
            return arr;
        }, ct);

        view["corrections"] = corrections;
        return view;
    }

    private static async Task<FiscalEventRow> LoadEventRowAsync(DbSession db, string tenantId, Guid id, CancellationToken ct) =>
        await db.ReadAsync(tenantId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, kind, environment, document_id, sequence, model, series, number_start, number_end,
                       year, text, status, protocol, messages::text, xml_path, pdf_path, created_at
                from fiscal_event
                where tenant_id = public.core_tenant($1) and id = $2
                """, conn);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Evento fiscal");
            return ReadEventRow(r);
        }, ct);

    private static FiscalEventRow ReadEventRow(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0),
        Kind: r.GetString(1),
        Environment: r.GetString(2),
        DocumentId: r.IsDBNull(3) ? null : r.GetGuid(3),
        Sequence: r.IsDBNull(4) ? null : r.GetInt16(4),
        Model: r.GetInt16(5),
        Series: r.IsDBNull(6) ? null : r.GetInt16(6),
        NumberStart: r.IsDBNull(7) ? null : r.GetInt32(7),
        NumberEnd: r.IsDBNull(8) ? null : r.GetInt32(8),
        Year: r.IsDBNull(9) ? null : r.GetInt16(9),
        Text: r.GetString(10),
        Status: r.GetString(11),
        Protocol: r.IsDBNull(12) ? null : r.GetString(12),
        MessagesJson: r.IsDBNull(13) ? "[]" : r.GetString(13),
        XmlPath: r.IsDBNull(14) ? null : r.GetString(14),
        PdfPath: r.IsDBNull(15) ? null : r.GetString(15),
        CreatedAt: r.GetFieldValue<DateTimeOffset>(16));

    private static JsonObject BuildEventView(FiscalEventRow e)
    {
        var obj = new JsonObject
        {
            ["id"] = e.Id.ToString(),
            ["kind"] = e.Kind,
            ["environment"] = e.Environment,
            ["status"] = e.Status,
            ["text"] = e.Text,
            ["protocol"] = e.Protocol,
            ["messages"] = NormalizeMessages(e.MessagesJson),
            ["createdAt"] = FormatInstant(e.CreatedAt)
        };
        if (e.Kind == "correction")
        {
            obj["documentId"] = e.DocumentId?.ToString();
            obj["sequence"] = e.Sequence;
        }
        else
        {
            obj["model"] = e.Model == ModelNfce ? "nfce" : "nfe";
            obj["series"] = e.Series;
            obj["start"] = e.NumberStart;
            obj["end"] = e.NumberEnd;
            obj["year"] = e.Year;
        }
        return obj;
    }

    private static async Task<StationCompanyMeta> LoadStationCompanyMetaAsync(NpgsqlConnection conn, string tenantId, CancellationToken ct)
    {
        string? cityIbge = null;
        var nfceEnabled = false;
        var nfceEnv = "homologacao";

        await using (var cmd = new NpgsqlCommand("""
            select c.city_ibge_code, coalesce(fs.nfce_enabled, false), coalesce(fs.nfce_environment, 'homologacao')
            from company c
            left join fiscal_settings fs on fs.tenant_id = c.tenant_id
            where c.id = $1
            """, conn))
        {
            cmd.Parameters.AddWithValue(tenantId);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            if (!await r.ReadAsync(ct))
                throw ProblemException.NotFound("Empresa");
            cityIbge = r.IsDBNull(0) ? null : r.GetString(0);
            nfceEnabled = r.GetBoolean(1);
            nfceEnv = r.GetString(2);
        }

        string? qrCodeUrl = null;
        string? consultUrl = null;
        await using (var urlCmd = new NpgsqlCommand("""
            select qr_code, consult_url
            from fiscal_document
            where tenant_id = public.core_tenant($1) and kind = 'nfce' and environment = $2
              and qr_code is not null and consult_url is not null
            order by (authorized_at is null), authorized_at desc
            limit 1
            """, conn))
        {
            urlCmd.Parameters.AddWithValue(tenantId);
            urlCmd.Parameters.AddWithValue(nfceEnv);
            await using var r = await urlCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                var rawQr = r.GetString(0);
                var qIdx = rawQr.IndexOf('?', StringComparison.Ordinal);
                qrCodeUrl = qIdx >= 0 ? rawQr[..qIdx] : rawQr;
                consultUrl = r.GetString(1);
            }
        }

        return new StationCompanyMeta(cityIbge, nfceEnabled, nfceEnv, qrCodeUrl, consultUrl);
    }

    private static async Task<JsonObject> BuildStationViewAsync(
        NpgsqlConnection conn,
        string tenantId,
        NfceStationRow st,
        StationCompanyMeta meta,
        CancellationToken ct)
    {
        await using var nextCmd = new NpgsqlCommand("""
            select greatest(
                (select coalesce(max(number::bigint), 0)
                 from fiscal_document
                 where tenant_id = public.core_tenant($1) and kind = 'nfce' and environment = $2 and series = $3 and number ~ '^[0-9]+$'),
                (select coalesce(max(number_end), 0)
                 from fiscal_event
                 where tenant_id = public.core_tenant($1) and kind = 'inutilization' and model = 65 and environment = $2 and series = $4
                   and status in ('pending', 'registered'))
            )
            """, conn);
        nextCmd.Parameters.AddWithValue(tenantId);
        nextCmd.Parameters.AddWithValue(meta.NfceEnvironment);
        nextCmd.Parameters.AddWithValue(st.Series.ToString(CultureInfo.InvariantCulture));
        nextCmd.Parameters.AddWithValue(st.Series);
        var last = (long)(await nextCmd.ExecuteScalarAsync(ct) ?? 0L);

        var ufCode = 0;
        if (meta.CityIbgeCode is { Length: >= 2 } ibge)
            int.TryParse(ibge[..2], NumberStyles.None, CultureInfo.InvariantCulture, out ufCode);

        string? reason = null;
        if (!meta.NfceEnabled)
            reason = "A emissão de NFC-e não está ligada em Configurações › Fiscal.";
        else if (ufCode == 0)
            reason = "Falta o endereço da empresa, com o código IBGE da cidade.";
        else if (string.IsNullOrEmpty(meta.QrCodeUrl))
            reason = "Emita uma NFC-e online neste ambiente primeiro: dela vem o endereço do QR code do estado.";

        return new JsonObject
        {
            ["id"] = st.Id.ToString(),
            ["name"] = st.Name,
            ["series"] = st.Series,
            ["environment"] = meta.NfceEnvironment,
            ["nextNumber"] = last + 1,
            ["cnpj"] = tenantId,
            ["ufCode"] = ufCode,
            ["qrCodeUrl"] = string.IsNullOrEmpty(meta.QrCodeUrl) ? null : meta.QrCodeUrl,
            ["consultUrl"] = string.IsNullOrEmpty(meta.ConsultUrl) ? null : meta.ConsultUrl,
            ["available"] = reason is null,
            ["reason"] = reason,
            ["seenAt"] = FormatInstant(st.SeenAt),
            ["createdAt"] = FormatInstant(st.CreatedAt)
        };
    }

    private static async Task<JsonObject> LoadFiscalSettingsViewAsync(DbSession db, string tenantId, CancellationToken ct) =>
        await db.ReadAsync(tenantId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select c.tax_regime, c.email, c.street, c.number, c.district, c.zip_code, c.city_ibge_code, c.state,
                       c.state_registration, c.municipal_registration,
                       coalesce(fs.nfe_enabled, false), coalesce(fs.nfe_environment, 'homologacao'),
                       coalesce(fs.nfe_series, 1::smallint), coalesce(fs.nfe_next_number_homologacao, 1), coalesce(fs.nfe_next_number_producao, 1),
                       coalesce(fs.nfe_operation_nature, 'Venda de mercadoria'),
                       coalesce(fs.nfe_cfop_internal, '5102'), coalesce(fs.nfe_cfop_interstate, '6102'), fs.nfe_additional_info,
                       coalesce(fs.nfce_enabled, false), coalesce(fs.nfce_environment, 'homologacao'),
                       coalesce(fs.nfce_series, 1::smallint), coalesce(fs.nfce_next_number_homologacao, 1), coalesce(fs.nfce_next_number_producao, 1),
                       fs.nfce_csc_id, (fs.nfce_csc_sealed is not null),
                       coalesce(fs.nfse_enabled, false), coalesce(fs.nfse_environment, 'homologacao'),
                       fs.nfse_national_code, fs.nfse_municipal_code, fs.nfse_iss_rate, coalesce(fs.nfse_special_regime, 0::smallint),
                       fs.nfse_provider, coalesce(fs.nfse_city_environments, '{}'::varchar[]), coalesce(fs.nfse_city_credentials, '{}'::varchar[]),
                       (fs.nfse_prefecture_sealed is not null),
                       fs.certificate_subject, fs.certificate_cnpj, fs.certificate_issuer, fs.certificate_serial,
                       fs.certificate_thumbprint, fs.certificate_valid_from, fs.certificate_valid_until, fs.certificate_uploaded_at,
                       fs.acbr_synced_at
                from company c
                left join fiscal_settings fs on fs.tenant_id = c.tenant_id
                where c.id = $1
                """, conn);
            cmd.Parameters.AddWithValue(tenantId);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Empresa");

            var taxRegime = r.GetString(0);
            var crt = taxRegime switch { "simples_nacional" => 1, "simples_excesso" => 2, "mei" => 4, _ => 3 };
            var nfeEnabled = r.GetBoolean(10);
            var nfceEnabled = r.GetBoolean(19);
            var nfseEnabled = r.GetBoolean(26);
            var nationalCode = r.IsDBNull(28) ? null : r.GetString(28);
            var issRate = r.IsDBNull(30) ? (decimal?)null : r.GetDecimal(30);
            var cityEnvs = r.GetFieldValue<string[]>(33);
            var cityCreds = r.GetFieldValue<string[]>(34);
            var prefSet = r.GetBoolean(35);
            var certValidUntil = r.IsDBNull(42) ? (DateTimeOffset?)null : r.GetFieldValue<DateTimeOffset>(42);
            var now = DateTimeOffset.UtcNow;

            JsonObject? certObj = null;
            if (certValidUntil is { } until)
            {
                certObj = new JsonObject
                {
                    ["subject"] = r.IsDBNull(36) ? null : r.GetString(36),
                    ["cnpj"] = r.IsDBNull(37) ? null : r.GetString(37),
                    ["issuer"] = r.IsDBNull(38) ? null : r.GetString(38),
                    ["serialNumber"] = r.IsDBNull(39) ? null : r.GetString(39),
                    ["thumbprint"] = r.IsDBNull(40) ? null : r.GetString(40),
                    ["validFrom"] = r.IsDBNull(41) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(41)),
                    ["validUntil"] = FormatInstant(until),
                    ["daysLeft"] = (int)Math.Ceiling((until - now).TotalHours / 24.0),
                    ["expired"] = now >= until,
                    ["uploadedAt"] = r.IsDBNull(43) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(43))
                };
            }

            var missing = new JsonArray();
            if (r.IsDBNull(1) || string.IsNullOrEmpty(r.GetString(1))) missing.Add((JsonNode)JsonValue.Create("email")!);
            if (r.IsDBNull(2) || r.IsDBNull(3) || r.IsDBNull(4) || r.IsDBNull(5) || r.IsDBNull(6) || r.IsDBNull(7))
                missing.Add((JsonNode)JsonValue.Create("address")!);
            if (nfeEnabled || nfceEnabled)
            {
                if (r.IsDBNull(8) || string.IsNullOrEmpty(r.GetString(8))) missing.Add((JsonNode)JsonValue.Create("stateRegistration")!);
                if (crt == 3) missing.Add((JsonNode)JsonValue.Create("taxRegime")!);
            }
            if (nfseEnabled)
            {
                if (r.IsDBNull(9) || string.IsNullOrEmpty(r.GetString(9))) missing.Add((JsonNode)JsonValue.Create("municipalRegistration")!);
                if (string.IsNullOrEmpty(nationalCode)) missing.Add((JsonNode)JsonValue.Create("nationalCode")!);
                if (cityCreds.Length > 0 && !prefSet) missing.Add((JsonNode)JsonValue.Create("prefectureCredentials")!);
            }
            if (!certValidUntil.HasValue) missing.Add((JsonNode)JsonValue.Create("certificate")!);
            else if (now >= certValidUntil.Value) missing.Add((JsonNode)JsonValue.Create("certificateExpired")!);

            var envsArr = new JsonArray();
            foreach (var v in cityEnvs) envsArr.Add((JsonNode?)JsonValue.Create(v));
            var credsArr = new JsonArray();
            foreach (var v in cityCreds) credsArr.Add((JsonNode?)JsonValue.Create(v));

            return new JsonObject
            {
                ["available"] = true,
                ["nfe"] = new JsonObject
                {
                    ["enabled"] = nfeEnabled,
                    ["environment"] = r.GetString(11),
                    ["series"] = r.GetInt16(12),
                    ["nextNumberHomologacao"] = r.GetInt32(13),
                    ["nextNumberProducao"] = r.GetInt32(14),
                    ["operationNature"] = r.GetString(15),
                    ["cfopInternal"] = r.GetString(16),
                    ["cfopInterstate"] = r.GetString(17),
                    ["additionalInfo"] = r.IsDBNull(18) ? null : r.GetString(18),
                    ["crt"] = crt
                },
                ["nfce"] = new JsonObject
                {
                    ["enabled"] = nfceEnabled,
                    ["environment"] = r.GetString(20),
                    ["series"] = r.GetInt16(21),
                    ["nextNumberHomologacao"] = r.GetInt32(22),
                    ["nextNumberProducao"] = r.GetInt32(23),
                    ["cscId"] = r.IsDBNull(24) ? null : r.GetInt32(24),
                    ["cscSet"] = r.GetBoolean(25)
                },
                ["nfse"] = new JsonObject
                {
                    ["enabled"] = nfseEnabled,
                    ["environment"] = r.GetString(27),
                    ["nationalCode"] = nationalCode,
                    ["municipalCode"] = r.IsDBNull(29) ? null : r.GetString(29),
                    ["issRate"] = issRate?.ToString("F2", CultureInfo.InvariantCulture),
                    ["specialRegime"] = r.GetInt16(31),
                    ["provider"] = r.IsDBNull(32) ? null : r.GetString(32),
                    ["cityEnvironments"] = envsArr,
                    ["cityCredentials"] = credsArr,
                    ["prefectureCredentialsSet"] = prefSet
                },
                ["certificate"] = certObj,
                ["syncedAt"] = r.IsDBNull(44) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(44)),
                ["missing"] = missing
            };
        }, ct);

    private static async Task CheckPlanFiscalLimitAsync(
        NpgsqlConnection conn,
        NpgsqlTransaction tx,
        string companyId,
        DateTimeOffset now,
        CancellationToken ct)
    {
        await using (var lockCmd = new NpgsqlCommand("select 1 from subscription where company_id = $1 for update", conn, tx))
        {
            lockCmd.Parameters.AddWithValue(companyId);
            await lockCmd.ExecuteScalarAsync(ct);
        }

        string? planName = null;
        int? maxDocs = null;
        await using (var planCmd = new NpgsqlCommand("""
            select p.name, p.max_fiscal_documents
            from subscription s
            join plan p on p.id = s.plan_id
            where s.company_id = $1
            """, conn, tx))
        {
            planCmd.Parameters.AddWithValue(companyId);
            await using var r = await planCmd.ExecuteReaderAsync(ct);
            if (await r.ReadAsync(ct))
            {
                planName = r.GetString(0);
                maxDocs = r.IsDBNull(1) ? null : r.GetInt32(1);
            }
        }

        if (!maxDocs.HasValue)
            return;

        var local = now.ToOffset(SaoPauloOffset);
        var monthStart = new DateTimeOffset(local.Year, local.Month, 1, 0, 0, 0, SaoPauloOffset).ToUniversalTime();

        await using var cntCmd = new NpgsqlCommand("""
            select (select count(*) from fiscal_document where tenant_id = public.core_tenant($1) and created_at >= $2)
                 + (select count(*) from fiscal_event where tenant_id = public.core_tenant($1) and created_at >= $2)
            """, conn, tx);
        cntCmd.Parameters.AddWithValue(companyId);
        cntCmd.Parameters.AddWithValue(monthStart);
        var used = (long)(await cntCmd.ExecuteScalarAsync(ct) ?? 0L);

        if (used >= maxDocs.Value)
        {
            var limit = maxDocs.Value;
            throw ProblemException.Conflict("plan_limit",
                $"O plano {planName} permite {(limit == 1 ? "1 nota" : $"{limit} notas")} por mês. Troque de plano em Configurações > Assinatura.");
        }
    }

    private static async Task<SealedCertificatePayload> LoadCertificateVaultAsync(
        IFileStorage storage,
        SecretSealer sealer,
        string tenantId,
        CancellationToken ct)
    {
        var cert = await TryLoadCertificateVaultAsync(storage, sealer, tenantId, ct);
        return cert ?? throw ProblemException.Conflict("fiscal_certificate_missing",
            "Envie o certificado digital A1 em PUT /v1/fiscal/certificate antes de emitir ou alterar documentos fiscais.");
    }

    private static async Task<SealedCertificatePayload?> TryLoadCertificateVaultAsync(
        IFileStorage storage,
        SecretSealer sealer,
        string tenantId,
        CancellationToken ct)
    {
        var bytes = await storage.ReadAsync(FiscalEndpoints.CertificateStorageKey(tenantId), ct);
        if (bytes is null || bytes.Length == 0)
            return null;

        try
        {
            var sealedStr = Encoding.UTF8.GetString(bytes);
            var plainJson = sealer.UnsealString(sealedStr);
            return JsonSerializer.Deserialize(plainJson, AppJsonContext.Default.SealedCertificatePayload);
        }
        catch
        {
            return null;
        }
    }

    private static byte[] RenderEventPdf(FiscalEventRow ev, string companyName, string cnpj)
    {
        PdfDocumentRenderer.EnsureFontResolver();

        using var document = new PdfDocument();
        var title = ev.Kind == "correction"
            ? $"Carta de Correção Eletrônica (CC-e) #{ev.Sequence}"
            : $"Inutilização de Numeração ({(ev.Model == ModelNfce ? "NFC-e" : "NF-e")})";
        document.Info.Title = title;
        document.Info.Creator = "decisao.net Core AOT";

        var page = document.AddPage();
        page.Size = PageSize.A4;

        using var gfx = XGraphics.FromPdfPage(page);
        var titleFont = new XFont("Sans", 15, XFontStyleEx.Bold);
        var headerFont = new XFont("Sans", 11, XFontStyleEx.Bold);
        var bodyFont = new XFont("Sans", 10, XFontStyleEx.Regular);

        double y = 40;
        gfx.DrawString(title, titleFont, XBrushes.Black, new XPoint(40, y));
        y += 26;
        gfx.DrawLine(XPens.Black, 40, y, page.Width.Point - 40, y);
        y += 22;

        if (!string.Equals(ev.Environment, "producao", StringComparison.OrdinalIgnoreCase))
        {
            gfx.DrawString("EMITIDO EM AMBIENTE DE HOMOLOGAÇÃO - SEM VALOR FISCAL", headerFont, XBrushes.DarkRed, new XPoint(40, y));
            y += 22;
        }

        gfx.DrawString($"Emitente: {companyName} (CNPJ: {cnpj})", bodyFont, XBrushes.Black, new XPoint(40, y));
        y += 18;
        gfx.DrawString($"Status: {ev.Status.ToUpperInvariant()}   Protocolo: {ev.Protocol ?? "-"}", headerFont, XBrushes.Black, new XPoint(40, y));
        y += 20;

        if (ev.Kind == "correction")
        {
            gfx.DrawString($"Documento: {ev.DocumentId}   Sequência: {ev.Sequence}", bodyFont, XBrushes.Black, new XPoint(40, y));
            y += 22;
            gfx.DrawString("Texto da Correção:", headerFont, XBrushes.Black, new XPoint(40, y));
        }
        else
        {
            gfx.DrawString($"Modelo: {ev.Model}   Série: {ev.Series}   Faixa: {ev.NumberStart} a {ev.NumberEnd}   Ano: {ev.Year}",
                bodyFont, XBrushes.Black, new XPoint(40, y));
            y += 22;
            gfx.DrawString("Justificativa:", headerFont, XBrushes.Black, new XPoint(40, y));
        }

        y += 18;
        gfx.DrawString(ev.Text, bodyFont, XBrushes.Black, new XPoint(40, y));
        y += 26;
        gfx.DrawString($"Registrado em: {ev.CreatedAt.ToOffset(SaoPauloOffset):dd/MM/yyyy HH:mm:ss}", bodyFont, XBrushes.Black, new XPoint(40, y));

        using var ms = new MemoryStream();
        document.Save(ms, false);
        return ms.ToArray();
    }

    private static JsonArray NormalizeMessages(string json)
    {
        var result = new JsonArray();
        if (string.IsNullOrWhiteSpace(json))
            return result;

        try
        {
            if (JsonNode.Parse(json) is JsonArray arr)
            {
                foreach (var node in arr)
                {
                    if (node is not JsonObject o) continue;
                    var code = GetString(o, "code") ?? string.Empty;
                    var description = GetString(o, "description") ?? GetString(o, "message") ?? string.Empty;
                    var correction = BlankToNull(GetString(o, "correction"));
                    result.Add((JsonNode)new JsonObject
                    {
                        ["code"] = code,
                        ["description"] = description,
                        ["correction"] = correction
                    });
                }
            }
        }
        catch
        {
            // Ignore malformed JSON messages
        }
        return result;
    }

    private static JsonArray MakeMessagesArray(params (string Code, string Description, string? Correction)[] items)
    {
        var arr = new JsonArray();
        foreach (var (code, desc, corr) in items)
        {
            arr.Add((JsonNode)new JsonObject
            {
                ["code"] = code,
                ["description"] = desc,
                ["correction"] = string.IsNullOrEmpty(corr) ? null : corr
            });
        }
        return arr;
    }

    private static async Task<JsonObject?> ReadJsonObjectAsync(HttpContext ctx, bool required, CancellationToken ct)
    {
        var contentType = ctx.Request.ContentType?.ToLowerInvariant() ?? string.Empty;
        if (contentType.Length > 0 && !contentType.StartsWith("application/json", StringComparison.Ordinal) && !contentType.Contains("+json", StringComparison.Ordinal))
            throw ProblemException.UnsupportedMediaType();

        using var reader = new StreamReader(ctx.Request.Body, Encoding.UTF8);
        var raw = await reader.ReadToEndAsync(ct);
        if (string.IsNullOrWhiteSpace(raw))
        {
            if (required)
                throw ProblemException.Invalid("request", "não deve ser nulo");
            return null;
        }

        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(raw);
        }
        catch (JsonException ex)
        {
            throw ProblemException.BadRequest($"JSON inválido: {ex.Message}");
        }

        if (parsed is not JsonObject obj)
            throw ProblemException.BadRequest("JSON inválido: o corpo deve ser um objeto.");

        return obj;
    }

    private static string? GetString(JsonObject? obj, string key)
    {
        if (obj is null || !obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        return node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : null;
    }

    private static long? GetLong(JsonObject? obj, string key)
    {
        if (obj is null || !obj.TryGetPropertyValue(key, out var node) || node is null)
            return null;
        if (node.GetValueKind() == JsonValueKind.Number && node.AsValue().TryGetValue<long>(out var l))
            return l;
        return null;
    }

    private static string? BlankToNull(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static int RuneLength(string s)
    {
        var count = 0;
        foreach (var _ in s.EnumerateRunes())
            count++;
        return count;
    }

    private static DateTimeOffset StartOfSaoPauloDay(DateOnly date) =>
        new DateTimeOffset(date.Year, date.Month, date.Day, 0, 0, 0, SaoPauloOffset).ToUniversalTime();

    private static string FormatMoney2(decimal d) =>
        Math.Round(d, 2, MidpointRounding.AwayFromZero).ToString("F2", CultureInfo.InvariantCulture);

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static string? FormatInstantNullable(DateTimeOffset? dt) =>
        dt.HasValue ? FormatInstant(dt.Value) : null;

    private static string OriginBase(HttpRequest req) => $"{req.Scheme}://{req.Host}";

    private static ProblemException InvalidStatus(string status, string action) =>
        ProblemException.Conflict("invalid_status", $"Não é possível {action} no status '{status}'.");
}
