using System.Globalization;
using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Features.Reports;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Infrastructure.Serialization;
using Decisao.Core.Api.Infrastructure.Storage;
using Npgsql;
using NpgsqlTypes;

namespace Decisao.Core.Api.Features.Fiscal;

public static class FiscalDocumentsEndpoints
{
    public static void MapFiscalDocumentEndpoints(this IEndpointRouteBuilder routes)
    {
        routes.MapPost("/v1/sales-orders/{id:guid}/nfe", EmitNfeAsync)
            .WithTags("Fiscal")
            .WithSummary("Emit NF-e (model 55) for a sales order via local Unimake.DFe worker");

        routes.MapPost("/v1/sales-orders/{id:guid}/nfce", EmitNfceAsync)
            .WithTags("Fiscal")
            .WithSummary("Emit NFC-e (model 65) for a sales order via local Unimake.DFe worker");

        routes.MapPost("/v1/service-orders/{id:guid}/nfse", EmitNfseAsync)
            .WithTags("Fiscal")
            .WithSummary("Emit NFS-e for a service order locally via OpenAC.Net.NFSe");
    }

    private static async Task<IResult> ListDocumentsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var kind = ctx.Request.Query["kind"].ToString().Trim();
        var status = ctx.Request.Query["status"].ToString().Trim();
        var sourceType = ctx.Request.Query["sourceType"].ToString().Trim();
        var sourceIdStr = ctx.Request.Query["sourceId"].ToString().Trim();
        Guid? sourceId = Guid.TryParse(sourceIdStr, out var parsedSource) ? parsedSource : null;

        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var where = new List<string> { "tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1)" };
            var args = new List<object> { caller.CompanyId };
            if (!string.IsNullOrEmpty(kind))
            {
                args.Add(kind);
                where.Add($"kind = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(status))
            {
                args.Add(status);
                where.Add($"status = ${args.Count}");
            }
            if (!string.IsNullOrEmpty(sourceType))
            {
                args.Add(sourceType);
                where.Add($"source_type = ${args.Count}");
            }
            if (sourceId.HasValue)
            {
                args.Add(sourceId.Value);
                where.Add($"source_id = ${args.Count}");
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
                       access_key, verification_code, link_url, customer_name, amount, messages::text,
                       xml_path, pdf_path, issued_at, authorized_at, cancel_reason, cancelled_at, created_at
                from fiscal_document
                where {whereSql}
                order by created_at desc nulls last, id desc
                limit ${limitParam} offset ${offsetParam}
                """, conn);
            foreach (var a in args) cmd.Parameters.AddWithValue(a);

            var list = new List<FiscalDocumentResponse>();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
                list.Add(ReadDocument(r));
            return (list.ToArray(), totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return Results.Json(items, AppJsonContext.Default.FiscalDocumentResponseArray);
    }

    private static async Task<IResult> GetDocumentAsync(HttpContext ctx, Guid id, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var doc = await LoadDocumentAsync(db, caller.CompanyId, id, ct);
        return Results.Json(doc, AppJsonContext.Default.FiscalDocumentResponse);
    }

    private static async Task<IResult> GetDocumentXmlAsync(HttpContext ctx, Guid id, DbSession db, IFileStorage storage, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var (xmlPath, kind, number) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand(
                "select xml_path, kind, coalesce(number, id::text) from fiscal_document where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2",
                conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Documento fiscal");
            return (r.IsDBNull(0) ? null : r.GetString(0), r.GetString(1), r.GetString(2));
        }, ct);

        if (string.IsNullOrEmpty(xmlPath))
            throw ProblemException.NotFound("XML do documento fiscal");

        var bytes = await storage.ReadAsync(xmlPath, ct);
        if (bytes is null)
            throw ProblemException.NotFound("XML do documento fiscal");

        return Results.File(bytes, "application/xml", $"{kind}-{number}.xml");
    }

    private static async Task<IResult> GetDocumentPdfAsync(HttpContext ctx, Guid id, DbSession db, IFileStorage storage, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var row = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select fd.pdf_path, fd.kind, coalesce(fd.series, '1'), coalesce(fd.number, '0'), fd.access_key,
                       fd.environment, fd.status, coalesce(fd.customer_name, 'Consumidor'), fd.amount, fd.source_code,
                       c.legal_name, c.id
                from fiscal_document fd
                join company c on c.company_uuid = fd.company_uuid
                where fd.tenant_id = public.core_tenant($1) and fd.company_uuid = public.core_company($1) and fd.id = $2
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Documento fiscal");
            return (
                PdfPath: r.IsDBNull(0) ? null : r.GetString(0),
                Kind: r.GetString(1),
                Series: r.GetString(2),
                Number: r.GetString(3),
                AccessKey: r.IsDBNull(4) ? null : r.GetString(4),
                Environment: r.GetString(5),
                Status: r.GetString(6),
                CustomerName: r.GetString(7),
                Amount: r.GetDecimal(8),
                SourceCode: r.GetString(9),
                EmitterName: r.GetString(10),
                EmitterCnpj: r.GetString(11));
        }, ct);

        if (!string.IsNullOrEmpty(row.PdfPath))
        {
            var stored = await storage.ReadAsync(row.PdfPath, ct);
            if (stored is not null)
                return Results.File(stored, "application/pdf", $"{row.Kind}-{row.Number}.pdf");
        }

        byte[] pdf = row.Kind == "nfse"
            ? await PdfDocumentRenderer.RenderSimpleDanfseAsync(new DanfsePreviewRequest(
                Number: row.Number,
                ProviderName: row.EmitterName,
                ProviderCnpj: row.EmitterCnpj,
                CustomerName: row.CustomerName,
                ServiceDescription: $"Referente ao documento {row.SourceCode}",
                Amount: row.Amount), ct)
            : await PdfDocumentRenderer.RenderSimpleDanfeAsync(
                row.Kind, row.Series, row.Number, row.AccessKey, row.Environment, row.Status,
                row.EmitterName, row.EmitterCnpj, row.CustomerName, row.Amount, row.SourceCode, ct);

        return Results.File(pdf, "application/pdf", $"{row.Kind}-{row.Number}.pdf");
    }

    private static Task<IResult> EmitNfeAsync(
        HttpContext ctx,
        Guid id,
        EmitFiscalRequest? req,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct) =>
        EmitSaleNfeInternalAsync(ctx, id, model: 55, req ?? new EmitFiscalRequest(), db, sealer, storage, worker, ct);

    private static Task<IResult> EmitNfceAsync(
        HttpContext ctx,
        Guid id,
        EmitFiscalRequest? req,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct) =>
        EmitSaleNfeInternalAsync(ctx, id, model: 65, req ?? new EmitFiscalRequest(), db, sealer, storage, worker, ct);

    private static async Task<IResult> EmitSaleNfeInternalAsync(
        HttpContext ctx,
        Guid saleId,
        int model,
        EmitFiscalRequest req,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.emit", ct);
        var kind = model == 65 ? "nfce" : "nfe";
        var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);

        // Load sales order, items, company, and fiscal_settings + allocate next fiscal number atomically
        var prep = await PrepareSaleEmissionAsync(db, caller, saleId, model, req, sealer, ct);

        var (accessKey, enviXml) = LocalNfseService.BuildNfe400EnviXml(prep.BuildContext);
        var workerResp = await worker.EmitNfeAsync(new WorkerEmitNfeRequest(
            UfCode: LocalNfseService.UfToIbgeCode(prep.BuildContext.EmitterState),
            Model: model,
            Production: prep.BuildContext.Production,
            PfxBase64: cert.PfxBase64,
            Password: cert.Password,
            NfeXml: enviXml,
            CscId: prep.CscId,
            CscToken: prep.CscToken), ct);

        var docId = Guid.CreateVersion7();
        var status = workerResp.Authorized ? "authorized" : "rejected";
        var finalAccessKey = string.IsNullOrWhiteSpace(workerResp.AccessKey) ? accessKey : workerResp.AccessKey;
        var xmlToStore = string.IsNullOrWhiteSpace(workerResp.AuthorizedXml) ? enviXml : workerResp.AuthorizedXml;
        var xmlPath = $"tenants/{caller.CompanyId}/fiscal/{kind}/{docId}.xml";
        await storage.PutAsync(xmlPath, Encoding.UTF8.GetBytes(xmlToStore), "application/xml", "private, max-age=31536000", ct);

        var pdfBytes = await PdfDocumentRenderer.RenderSimpleDanfeAsync(
            kind,
            prep.BuildContext.Series.ToString(CultureInfo.InvariantCulture),
            prep.BuildContext.Number.ToString(CultureInfo.InvariantCulture),
            finalAccessKey,
            prep.Environment,
            status,
            prep.BuildContext.EmitterLegalName,
            prep.BuildContext.EmitterCnpj,
            prep.BuildContext.CustomerName ?? "Consumidor",
            prep.BuildContext.TotalAmount,
            prep.SaleCode, ct);
        var pdfPath = $"tenants/{caller.CompanyId}/fiscal/{kind}/{docId}.pdf";
        await storage.PutAsync(pdfPath, pdfBytes, "application/pdf", "private, max-age=31536000", ct);

        FiscalMessageItem[] messages =
        [
            new(workerResp.StatusCode.ToString(CultureInfo.InvariantCulture), workerResp.Reason)
        ];
        var messagesJson = JsonSerializer.Serialize(messages, AppJsonContext.Default.FiscalMessageItemArray);
        var requestJson = JsonSerializer.Serialize(req, AppJsonContext.Default.EmitFiscalRequest);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var insertCmd = tx.CreateCommand("""
            insert into fiscal_document (
                company_uuid, id, kind, environment, source_type, source_id, source_code, status,
                series, number, access_key, verification_code, customer_name, amount, request, messages,
                issued_at, authorized_at, xml_path, pdf_path, created_at, created_by, updated_at, updated_by)
            values (public.core_company($1), $2, $3, $4, 'sales_order', $5, $6, $7, $8, $9, $10, $11, $12, $13, $14::jsonb, $15::jsonb,
                    $16, $17, $18, $19, $16, $20, $16, $20)
            """);
        insertCmd.Parameters.AddWithValue(caller.CompanyId);
        insertCmd.Parameters.AddWithValue(docId);
        insertCmd.Parameters.AddWithValue(kind);
        insertCmd.Parameters.AddWithValue(prep.Environment);
        insertCmd.Parameters.AddWithValue(saleId);
        insertCmd.Parameters.AddWithValue(prep.SaleCode);
        insertCmd.Parameters.AddWithValue(status);
        insertCmd.Parameters.AddWithValue(prep.BuildContext.Series.ToString(CultureInfo.InvariantCulture));
        insertCmd.Parameters.AddWithValue(prep.BuildContext.Number.ToString(CultureInfo.InvariantCulture));
        insertCmd.Parameters.AddWithValue(finalAccessKey);
        insertCmd.Parameters.AddWithValue((object?)workerResp.Protocol ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue((object?)prep.BuildContext.CustomerName ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue(prep.BuildContext.TotalAmount);
        insertCmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, requestJson);
        insertCmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, messagesJson);
        insertCmd.Parameters.AddWithValue(tx.Now);
        insertCmd.Parameters.AddWithValue(workerResp.Authorized ? (object)tx.Now : DBNull.Value);
        insertCmd.Parameters.AddWithValue(xmlPath);
        insertCmd.Parameters.AddWithValue(pdfPath);
        insertCmd.Parameters.AddWithValue(caller.UserId);
        await insertCmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        var created = await LoadDocumentAsync(db, caller.CompanyId, docId, ct);
        return Results.Json(created, AppJsonContext.Default.FiscalDocumentResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> EmitNfseAsync(
        HttpContext ctx,
        Guid id,
        EmitFiscalRequest? req,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        LocalNfseService nfse,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.emit", ct);
        req ??= new EmitFiscalRequest();
        var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
        var pfxBytes = Convert.FromBase64String(cert.PfxBase64);

        var data = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select so.code, so.status, so.subtotal_services, so.total, so.reported_issue,
                       p.name, p.document,
                       c.legal_name, c.municipal_registration, c.city_ibge_code,
                       coalesce(fs.nfse_enabled, false), coalesce(fs.nfse_environment, 'homologacao'),
                       fs.nfse_municipal_code, fs.nfse_national_code, coalesce(fs.nfse_iss_rate, 2.00)
                from active_service_order so
                join active_partner p on p.company_uuid = so.company_uuid and p.id = so.customer_id
                join company c on c.company_uuid = so.company_uuid
                left join fiscal_settings fs on fs.company_uuid = so.company_uuid
                where so.tenant_id = public.core_tenant($1) and so.company_uuid = public.core_company($1) and so.id = $2
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Ordem de serviço");

            return (
                Code: r.GetString(0),
                Status: r.GetString(1),
                SubtotalServices: r.GetDecimal(2),
                Total: r.GetDecimal(3),
                ReportedIssue: r.GetString(4),
                CustomerName: r.GetString(5),
                CustomerDoc: r.IsDBNull(6) ? string.Empty : r.GetString(6),
                EmitterLegalName: r.GetString(7),
                EmitterIm: r.IsDBNull(8) ? string.Empty : r.GetString(8),
                CityIbge: r.IsDBNull(9) ? "3550308" : r.GetString(9),
                NfseEnabled: r.GetBoolean(10),
                Environment: r.GetString(11),
                MunicipalCode: r.IsDBNull(12) ? null : r.GetString(12),
                NationalCode: r.IsDBNull(13) ? null : r.GetString(13),
                IssRate: r.GetDecimal(14));
        }, ct);

        if (data.Status == "cancelled")
            throw ProblemException.Conflict("service_order_cancelled", "Não é possível emitir NFS-e para uma ordem de serviço cancelada.");

        var env = string.IsNullOrWhiteSpace(req.Environment) ? data.Environment : req.Environment;
        if (env is not ("homologacao" or "producao"))
            throw ProblemException.Invalid("environment", "Ambiente deve ser 'homologacao' ou 'producao'.");

        var amount = data.SubtotalServices > 0 ? data.SubtotalServices : data.Total;
        var serviceDesc = string.IsNullOrWhiteSpace(req.ServiceDescription)
            ? $"Prestação de serviços referente à OS {data.Code}: {data.ReportedIssue}"
            : req.ServiceDescription.Trim();
        var serviceCode = req.ServiceCode ?? data.MunicipalCode ?? data.NationalCode ?? "14.01";
        var issRate = req.IssRate ?? data.IssRate;
        var ibge = int.TryParse(data.CityIbge, out var parsedIbge) ? parsedIbge : 3550308;

        long rpsNumber;
        await using (var seqTx = await db.BeginWriteAsync(caller, ct))
        {
            var seq = await seqTx.NextDocumentNumberAsync("nfse_rps", ct);
            rpsNumber = seq.Number;
            await seqTx.CommitAsync(ct);
        }

        var emission = await nfse.EmitMunicipalNfseAsync(
            ibgeCode: ibge,
            production: env == "producao",
            pfxBytes: pfxBytes,
            pfxPassword: cert.Password,
            rpsNumber: (int)rpsNumber,
            rpsSeries: "RPS",
            providerCnpj: caller.CompanyId,
            providerIm: data.EmitterIm,
            customerDocument: data.CustomerDoc,
            customerName: data.CustomerName,
            serviceCode: serviceCode,
            serviceDescription: serviceDesc,
            amount: amount,
            issRate: issRate,
            ct: ct);

        var docId = Guid.CreateVersion7();
        var docStatus = emission.Authorized ? "authorized" : emission.Pending ? "pending" : "error";
        string? xmlPath = null;
        if (!string.IsNullOrWhiteSpace(emission.Xml))
        {
            xmlPath = $"tenants/{caller.CompanyId}/fiscal/nfse/{docId}.xml";
            await storage.PutAsync(xmlPath, Encoding.UTF8.GetBytes(emission.Xml), "application/xml", "private, max-age=31536000", ct);
        }

        var pdfBytes = await PdfDocumentRenderer.RenderSimpleDanfseAsync(new DanfsePreviewRequest(
            Number: emission.Number ?? rpsNumber.ToString(CultureInfo.InvariantCulture),
            ProviderName: data.EmitterLegalName,
            ProviderCnpj: caller.CompanyId,
            CustomerName: data.CustomerName,
            ServiceDescription: serviceDesc,
            Amount: amount), ct);
        var pdfPath = $"tenants/{caller.CompanyId}/fiscal/nfse/{docId}.pdf";
        await storage.PutAsync(pdfPath, pdfBytes, "application/pdf", "private, max-age=31536000", ct);

        var messagesJson = JsonSerializer.Serialize(emission.Messages, AppJsonContext.Default.MunicipalMessageArray);
        var requestJson = JsonSerializer.Serialize(req, AppJsonContext.Default.EmitFiscalRequest);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var insertCmd = tx.CreateCommand("""
            insert into fiscal_document (
                company_uuid, id, kind, environment, source_type, source_id, source_code, status,
                series, number, verification_code, customer_name, amount, request, messages,
                issued_at, authorized_at, xml_path, pdf_path, created_at, created_by, updated_at, updated_by)
            values (public.core_company($1), $2, 'nfse', $3, 'service_order', $4, $5, $6, 'RPS', $7, $8, $9, $10, $11::jsonb, $12::jsonb,
                    $13, $14, $15, $16, $13, $17, $13, $17)
            """);
        insertCmd.Parameters.AddWithValue(caller.CompanyId);
        insertCmd.Parameters.AddWithValue(docId);
        insertCmd.Parameters.AddWithValue(env);
        insertCmd.Parameters.AddWithValue(id);
        insertCmd.Parameters.AddWithValue(data.Code);
        insertCmd.Parameters.AddWithValue(docStatus);
        insertCmd.Parameters.AddWithValue(emission.Number ?? rpsNumber.ToString(CultureInfo.InvariantCulture));
        insertCmd.Parameters.AddWithValue((object?)emission.VerificationCode ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue(data.CustomerName);
        insertCmd.Parameters.AddWithValue(amount);
        insertCmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, requestJson);
        insertCmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, messagesJson);
        insertCmd.Parameters.AddWithValue(tx.Now);
        insertCmd.Parameters.AddWithValue(emission.Authorized ? (object)tx.Now : DBNull.Value);
        insertCmd.Parameters.AddWithValue((object?)xmlPath ?? DBNull.Value);
        insertCmd.Parameters.AddWithValue(pdfPath);
        insertCmd.Parameters.AddWithValue(caller.UserId);
        await insertCmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        var created = await LoadDocumentAsync(db, caller.CompanyId, docId, ct);
        return Results.Json(created, AppJsonContext.Default.FiscalDocumentResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> CancelDocumentAsync(
        HttpContext ctx,
        Guid id,
        CancelFiscalDocumentRequest req,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.cancel", ct);
        var doc = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select fd.kind, fd.environment, fd.status, fd.access_key, fd.verification_code, c.state
                from fiscal_document fd
                join company c on c.company_uuid = fd.company_uuid
                where fd.tenant_id = public.core_tenant($1) and fd.company_uuid = public.core_company($1) and fd.id = $2
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Documento fiscal");
            return (
                Kind: r.GetString(0),
                Environment: r.GetString(1),
                Status: r.GetString(2),
                AccessKey: r.IsDBNull(3) ? null : r.GetString(3),
                Protocol: r.IsDBNull(4) ? null : r.GetString(4),
                State: r.IsDBNull(5) ? "SP" : r.GetString(5));
        }, ct);

        if (doc.Status != "authorized")
            throw ProblemException.Conflict("fiscal_invalid_status", "Apenas documentos autorizados podem ser cancelados.");

        bool approved;
        FiscalMessageItem[] msgs;
        if (doc.Kind is "nfe" or "nfce")
        {
            if (string.IsNullOrWhiteSpace(doc.AccessKey) || string.IsNullOrWhiteSpace(doc.Protocol))
                throw ProblemException.Conflict("fiscal_missing_protocol", "Documento sem chave de acesso ou protocolo de autorização.");

            var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
            var resp = await worker.CancelNfeAsync(new WorkerCancelNfeRequest(
                UfCode: LocalNfseService.UfToIbgeCode(doc.State),
                Model: doc.Kind == "nfce" ? 65 : 55,
                Production: doc.Environment == "producao",
                PfxBase64: cert.PfxBase64,
                Password: cert.Password,
                EmitterCnpj: caller.CompanyId,
                AccessKey: doc.AccessKey,
                Protocol: doc.Protocol,
                Justification: req.Reason.Trim()), ct);
            approved = resp.Approved;
            msgs = [new(resp.StatusCode.ToString(CultureInfo.InvariantCulture), resp.Reason)];
        }
        else
        {
            approved = true;
            msgs = [new("LOCAL_CANCEL", "Cancelamento de NFS-e registrado localmente.")];
        }

        var msgsJson = JsonSerializer.Serialize(msgs, AppJsonContext.Default.FiscalMessageItemArray);
        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var cmd = tx.CreateCommand("""
            update fiscal_document
            set status = $1,
                cancel_reason = $2,
                cancel_requested_at = $3,
                cancelled_at = $4,
                messages = $5::jsonb,
                updated_at = $3,
                updated_by = $6
            where tenant_id = public.core_tenant($7) and company_uuid = public.core_company($7) and id = $8
            """);
        cmd.Parameters.AddWithValue(approved ? "cancelled" : "authorized");
        cmd.Parameters.AddWithValue(req.Reason.Trim());
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(approved ? (object)tx.Now : DBNull.Value);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, msgsJson);
        cmd.Parameters.AddWithValue(caller.UserId);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue(id);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        var updated = await LoadDocumentAsync(db, caller.CompanyId, id, ct);
        return Results.Json(updated, AppJsonContext.Default.FiscalDocumentResponse);
    }

    private static async Task<IResult> SendCartaCorrecaoAsync(
        HttpContext ctx,
        Guid id,
        CartaCorrecaoRequest req,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.emit", ct);
        var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);

        var info = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select fd.kind, fd.environment, fd.status, fd.access_key, c.state,
                       coalesce((select max(sequence) from fiscal_event where company_uuid = fd.company_uuid and document_id = fd.id and kind = 'correction'), 0)
                from fiscal_document fd
                join company c on c.company_uuid = fd.company_uuid
                where fd.tenant_id = public.core_tenant($1) and fd.company_uuid = public.core_company($1) and fd.id = $2
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Documento fiscal");
            return (
                Kind: r.GetString(0),
                Environment: r.GetString(1),
                Status: r.GetString(2),
                AccessKey: r.IsDBNull(3) ? null : r.GetString(3),
                State: r.IsDBNull(4) ? "SP" : r.GetString(4),
                LastSeq: r.GetInt32(5));
        }, ct);

        if (info.Kind != "nfe")
            throw ProblemException.BadRequest("Carta de Correção (CC-e) é permitida apenas para NF-e (modelo 55).");
        if (info.Status != "authorized" || string.IsNullOrWhiteSpace(info.AccessKey))
            throw ProblemException.Conflict("fiscal_invalid_status", "A NF-e deve estar autorizada para emitir CC-e.");

        var nextSeq = (short)(info.LastSeq + 1);
        if (nextSeq > 20)
            throw ProblemException.Conflict("cce_limit_reached", "Uma NF-e permite no máximo 20 Cartas de Correção.");

        var workerResp = await worker.SendCartaCorrecaoAsync(new WorkerCceNfeRequest(
            UfCode: LocalNfseService.UfToIbgeCode(info.State),
            Production: info.Environment == "producao",
            PfxBase64: cert.PfxBase64,
            Password: cert.Password,
            EmitterCnpj: caller.CompanyId,
            AccessKey: info.AccessKey,
            SequenceNumber: nextSeq,
            CorrectionText: req.Correction.Trim()), ct);

        var eventId = Guid.CreateVersion7();
        var status = workerResp.Approved ? "registered" : "rejected";
        FiscalMessageItem[] msgs = [new(workerResp.StatusCode.ToString(CultureInfo.InvariantCulture), workerResp.Reason)];
        var msgsJson = JsonSerializer.Serialize(msgs, AppJsonContext.Default.FiscalMessageItemArray);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var cmd = tx.CreateCommand("""
            insert into fiscal_event (
                company_uuid, id, kind, environment, document_id, sequence, model, text, status, protocol,
                messages, created_at, created_by, updated_at, updated_by)
            values (public.core_company($1), $2, 'correction', $3, $4, $5, 55, $6, $7, $8, $9::jsonb, $10, $11, $10, $11)
            """);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue(eventId);
        cmd.Parameters.AddWithValue(info.Environment);
        cmd.Parameters.AddWithValue(id);
        cmd.Parameters.AddWithValue(nextSeq);
        cmd.Parameters.AddWithValue(req.Correction.Trim());
        cmd.Parameters.AddWithValue(status);
        cmd.Parameters.AddWithValue((object?)workerResp.Protocol ?? DBNull.Value);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, msgsJson);
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(caller.UserId);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        var ev = new FiscalEventResponse(
            eventId.ToString(), "correction", info.Environment, id.ToString(), nextSeq, 55,
            null, null, null, null, req.Correction.Trim(), status, workerResp.Protocol, msgs,
            FormatInstant(tx.Now));
        return Results.Json(ev, AppJsonContext.Default.FiscalEventResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> InutilizarNumeracaoAsync(
        HttpContext ctx,
        InutilizarNumeracaoRequest req,
        DbSession db,
        SecretSealer sealer,
        IFileStorage storage,
        FiscalWorkerClient worker,
        CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.emit", ct);
        if (req.Model is not (55 or 65))
            throw ProblemException.Invalid("model", "Modelo deve ser 55 (NF-e) ou 65 (NFC-e).");
        if (req.NumberEnd < req.NumberStart)
            throw ProblemException.Invalid("numberEnd", "Número final deve ser maior ou igual ao inicial.");

        var cert = await LoadCertificateVaultAsync(storage, sealer, caller.CompanyId, ct);
        var (state, env) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select c.state,
                       case when $2 = 65 then coalesce(fs.nfce_environment, 'homologacao')
                            else coalesce(fs.nfe_environment, 'homologacao') end
                from company c
                left join fiscal_settings fs on fs.company_uuid = c.company_uuid
                where c.id = $1
                """, conn);
            cmd.Parameters.AddWithValue(caller.CompanyId);
            cmd.Parameters.AddWithValue((int)req.Model);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Empresa");
            return (r.IsDBNull(0) ? "SP" : r.GetString(0), r.GetString(1));
        }, ct);

        var yearTwo = req.Year ?? (short)(DateTime.UtcNow.Year % 100);
        if (yearTwo >= 2000) yearTwo = (short)(yearTwo % 100);

        var workerResp = await worker.InutilizarAsync(new WorkerInutilizarNfeRequest(
            UfCode: LocalNfseService.UfToIbgeCode(state),
            Model: req.Model,
            Production: env == "producao",
            PfxBase64: cert.PfxBase64,
            Password: cert.Password,
            EmitterCnpj: caller.CompanyId,
            YearTwoDigits: yearTwo,
            Series: req.Series,
            NumberStart: req.NumberStart,
            NumberEnd: req.NumberEnd,
            Justification: req.Reason.Trim()), ct);

        var eventId = Guid.CreateVersion7();
        var status = workerResp.Approved ? "registered" : "rejected";
        FiscalMessageItem[] msgs = [new(workerResp.StatusCode.ToString(CultureInfo.InvariantCulture), workerResp.Reason)];
        var msgsJson = JsonSerializer.Serialize(msgs, AppJsonContext.Default.FiscalMessageItemArray);

        await using var tx = await db.BeginWriteAsync(caller, ct);
        await using var cmd = tx.CreateCommand("""
            insert into fiscal_event (
                company_uuid, id, kind, environment, model, series, number_start, number_end, year,
                text, status, protocol, messages, created_at, created_by, updated_at, updated_by)
            values (public.core_company($1), $2, 'inutilization', $3, $4, $5, $6, $7, $8, $9, $10, $11, $12::jsonb, $13, $14, $13, $14)
            """);
        cmd.Parameters.AddWithValue(caller.CompanyId);
        cmd.Parameters.AddWithValue(eventId);
        cmd.Parameters.AddWithValue(env);
        cmd.Parameters.AddWithValue(req.Model);
        cmd.Parameters.AddWithValue(req.Series);
        cmd.Parameters.AddWithValue(req.NumberStart);
        cmd.Parameters.AddWithValue(req.NumberEnd);
        cmd.Parameters.AddWithValue(yearTwo);
        cmd.Parameters.AddWithValue(req.Reason.Trim());
        cmd.Parameters.AddWithValue(status);
        cmd.Parameters.AddWithValue((object?)workerResp.Protocol ?? DBNull.Value);
        cmd.Parameters.AddWithValue(NpgsqlDbType.Jsonb, msgsJson);
        cmd.Parameters.AddWithValue(tx.Now);
        cmd.Parameters.AddWithValue(caller.UserId);
        await cmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        var ev = new FiscalEventResponse(
            eventId.ToString(), "inutilization", env, null, null, req.Model,
            req.Series, req.NumberStart, req.NumberEnd, yearTwo, req.Reason.Trim(),
            status, workerResp.Protocol, msgs, FormatInstant(tx.Now));
        return Results.Json(ev, AppJsonContext.Default.FiscalEventResponse, statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ListEventsAsync(HttpContext ctx, DbSession db, CancellationToken ct)
    {
        var caller = await AuthHelpers.AuthenticateAndRequireAsync(ctx, "fiscal.read", ct);
        var page = PageRequest.Parse(ctx.Request.Query);
        var kind = ctx.Request.Query["kind"].ToString().Trim();
        var docIdStr = ctx.Request.Query["documentId"].ToString().Trim();
        Guid? docId = Guid.TryParse(docIdStr, out var parsed) ? parsed : null;

        var (items, total) = await db.ReadAsync(caller.CompanyId, async (conn, token) =>
        {
            var where = new List<string> { "tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1)" };
            var args = new List<object> { caller.CompanyId };
            if (!string.IsNullOrEmpty(kind))
            {
                args.Add(kind);
                where.Add($"kind = ${args.Count}");
            }
            if (docId.HasValue)
            {
                args.Add(docId.Value);
                where.Add($"document_id = ${args.Count}");
            }

            var whereSql = string.Join(" and ", where);
            await using var countCmd = new NpgsqlCommand($"select count(*) from fiscal_event where {whereSql}", conn);
            foreach (var a in args) countCmd.Parameters.AddWithValue(a);
            var totalCount = (long)(await countCmd.ExecuteScalarAsync(token) ?? 0L);

            args.Add(page.Size);
            var limitParam = args.Count;
            args.Add(page.Offset);
            var offsetParam = args.Count;

            await using var cmd = new NpgsqlCommand($"""
                select id, kind, environment, document_id, sequence, model, series, number_start, number_end,
                       year, text, status, protocol, messages::text, created_at
                from fiscal_event
                where {whereSql}
                order by created_at desc, id desc
                limit ${limitParam} offset ${offsetParam}
                """, conn);
            foreach (var a in args) cmd.Parameters.AddWithValue(a);

            var list = new List<FiscalEventResponse>();
            await using var r = await cmd.ExecuteReaderAsync(token);
            while (await r.ReadAsync(token))
            {
                var msgs = ParseMessages(r.GetString(13));
                list.Add(new FiscalEventResponse(
                    r.GetGuid(0).ToString(),
                    r.GetString(1),
                    r.GetString(2),
                    r.IsDBNull(3) ? null : r.GetGuid(3).ToString(),
                    r.IsDBNull(4) ? null : r.GetInt16(4),
                    r.GetInt16(5),
                    r.IsDBNull(6) ? null : r.GetInt16(6),
                    r.IsDBNull(7) ? null : r.GetInt32(7),
                    r.IsDBNull(8) ? null : r.GetInt32(8),
                    r.IsDBNull(9) ? null : r.GetInt16(9),
                    r.GetString(10),
                    r.GetString(11),
                    r.IsDBNull(12) ? null : r.GetString(12),
                    msgs,
                    FormatInstant(r.GetFieldValue<DateTimeOffset>(14))));
            }
            return (list.ToArray(), totalCount);
        }, ct);

        PaginationHeaders.Apply(ctx, page, total);
        return Results.Json(items, AppJsonContext.Default.FiscalEventResponseArray);
    }

    private sealed record SaleEmissionPrep(
        string SaleCode,
        string Environment,
        string? CscId,
        string? CscToken,
        NfeBuildContext BuildContext);

    private static async Task<SaleEmissionPrep> PrepareSaleEmissionAsync(
        DbSession db,
        CallerContext caller,
        Guid saleId,
        int model,
        EmitFiscalRequest req,
        SecretSealer sealer,
        CancellationToken ct)
    {
        await using var tx = await db.BeginWriteAsync(caller, ct);

        // Lock fiscal_settings and fetch company + settings
        await using var fsCmd = tx.CreateCommand("""
            select c.legal_name, c.tax_regime, c.state_registration, c.street, c.number, c.district,
                   c.city, c.city_ibge_code, c.state, c.zip_code,
                   coalesce(fs.nfe_environment, 'homologacao'), coalesce(fs.nfe_series, 1),
                   coalesce(fs.nfe_next_number_homologacao, 1), coalesce(fs.nfe_next_number_producao, 1),
                   coalesce(fs.nfe_operation_nature, 'Venda de mercadoria'),
                   coalesce(fs.nfe_cfop_internal, '5102'), coalesce(fs.nfe_cfop_interstate, '6102'),
                   fs.nfe_additional_info,
                   coalesce(fs.nfce_environment, 'homologacao'), coalesce(fs.nfce_series, 1),
                   coalesce(fs.nfce_next_number_homologacao, 1), coalesce(fs.nfce_next_number_producao, 1),
                   fs.nfce_csc_id, fs.nfce_csc_sealed
            from company c
            left join fiscal_settings fs on fs.company_uuid = c.company_uuid
            where c.id = $1
            for update of c
            """);
        fsCmd.Parameters.AddWithValue(caller.CompanyId);

        string legalName, taxRegime, nfeEnv, opNature, cfopInt, cfopInter, nfceEnv;
        string? ie, street, num, district, city, cityIbge, state, zip, addInfo, cscSealed;
        short nfeSeries, nfceSeries;
        int nfeNextHom, nfeNextProd, nfceNextHom, nfceNextProd;
        int? cscId;

        await using (var r = await fsCmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct))
                throw ProblemException.NotFound("Empresa");
            legalName = r.GetString(0);
            taxRegime = r.GetString(1);
            ie = r.IsDBNull(2) ? null : r.GetString(2);
            street = r.IsDBNull(3) ? null : r.GetString(3);
            num = r.IsDBNull(4) ? null : r.GetString(4);
            district = r.IsDBNull(5) ? null : r.GetString(5);
            city = r.IsDBNull(6) ? null : r.GetString(6);
            cityIbge = r.IsDBNull(7) ? null : r.GetString(7);
            state = r.IsDBNull(8) ? "SP" : r.GetString(8);
            zip = r.IsDBNull(9) ? null : r.GetString(9);
            nfeEnv = r.GetString(10);
            nfeSeries = r.GetInt16(11);
            nfeNextHom = r.GetInt32(12);
            nfeNextProd = r.GetInt32(13);
            opNature = r.GetString(14);
            cfopInt = r.GetString(15);
            cfopInter = r.GetString(16);
            addInfo = r.IsDBNull(17) ? null : r.GetString(17);
            nfceEnv = r.GetString(18);
            nfceSeries = r.GetInt16(19);
            nfceNextHom = r.GetInt32(20);
            nfceNextProd = r.GetInt32(21);
            cscId = r.IsDBNull(22) ? null : r.GetInt32(22);
            cscSealed = r.IsDBNull(23) ? null : r.GetString(23);
        }

        var env = string.IsNullOrWhiteSpace(req.Environment)
            ? (model == 65 ? nfceEnv : nfeEnv)
            : req.Environment;
        if (env is not ("homologacao" or "producao"))
            throw ProblemException.Invalid("environment", "Ambiente deve ser 'homologacao' ou 'producao'.");

        var production = env == "producao";
        var series = model == 65 ? nfceSeries : nfeSeries;
        if (model == 65 && !production)
            await FiscalSeries.RequireCentralAsync(tx, caller, series, ct);
        var nextNumber = model == 65
            ? (production ? nfceNextProd : nfceNextHom)
            : (production ? nfeNextProd : nfeNextHom);

        // Fetch sales order
        await using var saleCmd = tx.CreateCommand("""
            select code, status, customer_name, customer_document, total, notes
            from active_sales_order
            where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2
            """);
        saleCmd.Parameters.AddWithValue(caller.CompanyId);
        saleCmd.Parameters.AddWithValue(saleId);
        string saleCode, saleStatus;
        string? custName, custDoc, saleNotes;
        decimal saleTotal;
        await using (var sr = await saleCmd.ExecuteReaderAsync(ct))
        {
            if (!await sr.ReadAsync(ct))
                throw ProblemException.NotFound("Pedido de venda");
            saleCode = sr.GetString(0);
            saleStatus = sr.GetString(1);
            custName = sr.IsDBNull(2) ? null : sr.GetString(2);
            custDoc = sr.IsDBNull(3) ? null : sr.GetString(3);
            saleTotal = sr.GetDecimal(4);
            saleNotes = sr.IsDBNull(5) ? null : sr.GetString(5);
        }

        if (saleStatus is "cancelled" or "expired" or "quote")
            throw ProblemException.Conflict("sales_order_invalid_status", "Apenas vendas confirmadas ou concluídas podem emitir nota fiscal.");

        if (!production)
        {
            await using var archived = tx.CreateCommand("""
                select 1 from nfce_contingency where tenant_id = $1 and company_uuid = $2
                  and sale_id = $3 and deleted_at is null
                """);
            archived.Parameters.AddWithValue(caller.TenantId);
            archived.Parameters.AddWithValue(caller.CompanyUuid);
            archived.Parameters.AddWithValue(saleId);
            if (await archived.ExecuteScalarAsync(ct) is not null)
                throw ProblemException.Conflict("source_already_linked", "Venda vinculada a uma NFC-e em contingência.");
        }

        // Fetch items
        await using var itemsCmd = tx.CreateCommand("""
            select p.sku, soi.description, p.ncm, p.cfop_default, coalesce(soi.unit_code, u.code, 'UN'),
                   soi.quantity, soi.unit_price, soi.discount_amount, coalesce(p.origin, 0), p.cst_csosn
            from active_sales_order_item soi
            join active_product p on p.company_uuid = soi.company_uuid and p.id = soi.product_id
            left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where soi.tenant_id = public.core_tenant($1) and soi.company_uuid = public.core_company($1) and soi.sales_order_id = $2
            order by soi.line
            """);
        itemsCmd.Parameters.AddWithValue(caller.CompanyId);
        itemsCmd.Parameters.AddWithValue(saleId);
        var items = new List<NfeItemBuildData>();
        await using (var ir = await itemsCmd.ExecuteReaderAsync(ct))
        {
            while (await ir.ReadAsync(ct))
            {
                items.Add(new NfeItemBuildData(
                    Sku: ir.IsDBNull(0) ? null : ir.GetString(0),
                    Description: ir.GetString(1),
                    Ncm: ir.IsDBNull(2) ? null : ir.GetString(2),
                    Cfop: ir.IsDBNull(3) ? null : ir.GetString(3),
                    Unit: ir.IsDBNull(4) ? "UN" : ir.GetString(4),
                    Quantity: ir.GetDecimal(5),
                    UnitPrice: ir.GetDecimal(6),
                    DiscountAmount: ir.GetDecimal(7),
                    Origin: ir.GetInt16(8),
                    CstCsosn: ir.IsDBNull(9) ? null : ir.GetString(9)));
            }
        }

        if (items.Count == 0)
            throw ProblemException.BadRequest("O pedido de venda não possui itens para emissão fiscal.");

        // Atomically advance the numbering sequence in fiscal_settings
        var seqColumn = (model, production) switch
        {
            (65, true) => "nfce_next_number_producao",
            (65, false) => "nfce_next_number_homologacao",
            (_, true) => "nfe_next_number_producao",
            _ => "nfe_next_number_homologacao"
        };
        await using var bumpCmd = tx.CreateCommand($"""
            insert into fiscal_settings (company_uuid, {seqColumn}, created_at, created_by, updated_at, updated_by)
            values (public.core_company($1), $2, $3, $4, $3, $4)
            on conflict (company_uuid) do update set {seqColumn} = excluded.{seqColumn}, updated_at = $3, updated_by = $4
            """);
        bumpCmd.Parameters.AddWithValue(caller.CompanyId);
        bumpCmd.Parameters.AddWithValue(nextNumber + 1);
        bumpCmd.Parameters.AddWithValue(tx.Now);
        bumpCmd.Parameters.AddWithValue(caller.UserId);
        await bumpCmd.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);

        string? cscToken = null;
        if (model == 65 && !string.IsNullOrEmpty(cscSealed))
            cscToken = sealer.UnsealString(cscSealed);

        var buildCtx = new NfeBuildContext(
            Model: model,
            Production: production,
            Series: series,
            Number: nextNumber,
            IssuedAt: tx.Now,
            OperationNature: opNature,
            CfopInternal: cfopInt,
            CfopInterstate: cfopInter,
            TaxRegime: taxRegime,
            EmitterCnpj: caller.CompanyId,
            EmitterLegalName: legalName,
            EmitterIe: ie,
            EmitterStreet: street,
            EmitterNumber: num,
            EmitterDistrict: district,
            EmitterCity: city,
            EmitterCityIbge: cityIbge,
            EmitterState: state,
            EmitterZip: zip,
            CustomerDocument: custDoc,
            CustomerName: custName,
            CustomerState: null,
            TotalAmount: saleTotal,
            AdditionalInfo: req.Notes ?? addInfo ?? saleNotes,
            Items: items);

        return new SaleEmissionPrep(saleCode, env, cscId?.ToString(CultureInfo.InvariantCulture), cscToken, buildCtx);
    }

    private static async Task<SealedCertificatePayload> LoadCertificateVaultAsync(
        IFileStorage storage,
        SecretSealer sealer,
        string tenantId,
        CancellationToken ct)
    {
        var bytes = await storage.ReadAsync(FiscalEndpoints.CertificateStorageKey(tenantId), ct);
        if (bytes is null || bytes.Length == 0)
            throw ProblemException.Conflict("fiscal_certificate_missing", "Envie o certificado digital A1 em PUT /v1/fiscal/certificate antes de emitir documentos fiscais.");

        var sealedStr = Encoding.UTF8.GetString(bytes);
        var plainJson = sealer.UnsealString(sealedStr);
        var payload = JsonSerializer.Deserialize(plainJson, AppJsonContext.Default.SealedCertificatePayload);
        return payload ?? throw ProblemException.Conflict("fiscal_certificate_corrupt", "Reenvie o certificado digital A1.");
    }

    private static async Task<FiscalDocumentResponse> LoadDocumentAsync(DbSession db, string tenantId, Guid id, CancellationToken ct) =>
        await db.ReadAsync(tenantId, async (conn, token) =>
        {
            await using var cmd = new NpgsqlCommand("""
                select id, kind, environment, source_type, source_id, source_code, status, series, number,
                       access_key, verification_code, link_url, customer_name, amount, messages::text,
                       xml_path, pdf_path, issued_at, authorized_at, cancel_reason, cancelled_at, created_at
                from fiscal_document
                where tenant_id = public.core_tenant($1) and company_uuid = public.core_company($1) and id = $2
                """, conn);
            cmd.Parameters.AddWithValue(tenantId);
            cmd.Parameters.AddWithValue(id);
            await using var r = await cmd.ExecuteReaderAsync(token);
            if (!await r.ReadAsync(token))
                throw ProblemException.NotFound("Documento fiscal");
            return ReadDocument(r);
        }, ct);

    private static FiscalDocumentResponse ReadDocument(NpgsqlDataReader r) => new(
        Id: r.GetGuid(0).ToString(),
        Kind: r.GetString(1),
        Environment: r.GetString(2),
        SourceType: r.GetString(3),
        SourceId: r.GetGuid(4).ToString(),
        SourceCode: r.GetString(5),
        Status: r.GetString(6),
        Series: r.IsDBNull(7) ? null : r.GetString(7),
        Number: r.IsDBNull(8) ? null : r.GetString(8),
        AccessKey: r.IsDBNull(9) ? null : r.GetString(9),
        VerificationCode: r.IsDBNull(10) ? null : r.GetString(10),
        LinkUrl: r.IsDBNull(11) ? null : r.GetString(11),
        CustomerName: r.IsDBNull(12) ? null : r.GetString(12),
        Amount: r.GetDecimal(13),
        Messages: ParseMessages(r.GetString(14)),
        HasXml: !r.IsDBNull(15),
        HasPdf: !r.IsDBNull(16),
        IssuedAt: r.IsDBNull(17) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(17)),
        AuthorizedAt: r.IsDBNull(18) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(18)),
        CancelReason: r.IsDBNull(19) ? null : r.GetString(19),
        CancelledAt: r.IsDBNull(20) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(20)),
        CreatedAt: r.IsDBNull(21) ? null : FormatInstant(r.GetFieldValue<DateTimeOffset>(21)));

    private static FiscalMessageItem[] ParseMessages(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize(json, AppJsonContext.Default.FiscalMessageItemArray) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static string FormatInstant(DateTimeOffset dt) =>
        dt.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
}
