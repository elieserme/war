using System.Globalization;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalDocumentsEndpoints
{
    private static async Task<GoodsIssue> PrepareSaleEmissionAsync(
        DbSession db,
        CallerContext caller,
        Guid saleId,
        int model,
        EmitFiscalRequest req,
        SecretSealer sealer,
        CancellationToken ct)
    {
        await using var tx = await db.BeginWriteAsync(caller, ct);

        // The company row also exists before the first fiscal settings record.
        var fsCmd = tx.Sql("""
            select c.legal_name, c.tax_regime, c.state_registration, c.street, c.number, c.district,
                   c.city, c.city_ibge_code, c.state, c.zip_code,
                   coalesce(fs.nfe_environment, 'homologacao'), coalesce(fs.nfe_series, 1),
                   coalesce(fs.nfe_operation_nature, 'Venda de mercadoria'),
                   coalesce(fs.nfe_cfop_internal, '5102'), coalesce(fs.nfe_cfop_interstate, '6102'),
                   fs.nfe_additional_info,
                   coalesce(fs.nfce_environment, 'homologacao'), coalesce(fs.nfce_series, 1),
                   fs.nfce_csc_id, fs.nfce_csc_sealed
            from company c
            left join fiscal_settings fs on fs.company_uuid = c.company_uuid
            where c.id = $1 and c.tenant_id = $2 and c.company_uuid = $3 and c.deleted_at is null
            for update of c
            """);

        string legalName, taxRegime, nfeEnv, opNature, cfopInt, cfopInter, nfceEnv;
        string? ie, street, num, district, city, cityIbge, state, zip, addInfo, cscSealed;
        short nfeSeries, nfceSeries;
        int? cscId;

        await using (var r = await fsCmd.ExecuteReaderAsync([caller.CompanyId, caller.TenantId, caller.CompanyUuid], cancellationToken: ct))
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
            opNature = r.GetString(12);
            cfopInt = r.GetString(13);
            cfopInter = r.GetString(14);
            addInfo = r.IsDBNull(15) ? null : r.GetString(15);
            nfceEnv = r.GetString(16);
            nfceSeries = r.GetInt16(17);
            cscId = r.IsDBNull(18) ? null : r.GetInt32(18);
            cscSealed = r.IsDBNull(19) ? null : r.GetString(19);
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

        var saleCmd = tx.Sql("""
            select s.code, s.status, s.customer_name, s.customer_document, s.total, s.notes, s.store_id, s.seller_id,
                   exists (select 1 from fiscal_document d
                           where d.tenant_id = $1 and d.company_uuid = $2 and d.source_type = 'sales_order'
                             and d.source_id = s.id and d.kind in ('nfe', 'nfce')
                             and d.status in ('pending', 'authorized', 'cancelling'))
            from active_sales_order s
            where s.tenant_id = $1 and s.company_uuid = $2 and s.id = $3
            """);
        string saleCode, saleStatus;
        bool alreadyIssued;
        string? custName, custDoc, saleNotes;
        decimal saleTotal;
        await using (var sr = await saleCmd.ExecuteReaderAsync(
            [caller.TenantId, caller.CompanyUuid, saleId], cancellationToken: ct))
        {
            if (!await sr.ReadAsync(ct))
                throw ProblemException.NotFound("Pedido de venda");
            caller.RequireStoreAccess(sr.GetGuid(6));
            if (!caller.Can("sales.view_all") && (sr.IsDBNull(7) || sr.GetGuid(7) != caller.UserId))
                throw ProblemException.NotFound("Pedido de venda");
            alreadyIssued = sr.GetBoolean(8);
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
            var archived = tx.Sql("""
                select 1 from nfce_contingency where tenant_id = $1 and company_uuid = $2
                  and sale_id = $3 and deleted_at is null
                """);
            if (await archived.ExecuteScalarAsync([caller.TenantId, caller.CompanyUuid, saleId], ct) is not null)
                throw ProblemException.Conflict("source_already_linked", "Venda vinculada a uma NFC-e em contingência.");
        }

        // A sale with a live invoice cannot be issued again under either model.
        if (alreadyIssued)
            throw ProblemException.Conflict("fiscal_document_exists", "A venda já tem uma NF-e ou NFC-e ativa.");

        var itemsCmd = tx.Sql("""
            select p.sku, soi.description, p.ncm, p.cfop_default, coalesce(soi.unit_code, u.code, 'UN'),
                   soi.quantity, soi.unit_price, soi.discount_amount, coalesce(p.origin, 0), p.cst_csosn
            from active_sales_order_item soi
            join active_product p on p.company_uuid = soi.company_uuid and p.id = soi.product_id
            left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
            where (soi.tenant_id, soi.company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
              and soi.sales_order_id = $2
            order by soi.line
            """);
        var items = new List<NfeItemBuildData>();
        await using (var ir = await itemsCmd.ExecuteReaderAsync([caller.CompanyId, saleId], cancellationToken: ct))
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

        // A concurrent issuer may have advanced the stored counter while the company lock was pending.
        var seqColumn = (model, production) switch
        {
            (65, true) => "nfce_next_number_producao",
            (65, false) => "nfce_next_number_homologacao",
            (_, true) => "nfe_next_number_producao",
            _ => "nfe_next_number_homologacao"
        };
        var reserve = tx.Sql($"""
            insert into fiscal_settings (company_uuid, {seqColumn}, created_at, created_by, updated_at, updated_by)
            values ($1, 2, $2, $3, $2, $3)
            on conflict (company_uuid) do update
            set {seqColumn} = fiscal_settings.{seqColumn} + 1, updated_at = $2, updated_by = $3
            where fiscal_settings.tenant_id = $4 and fiscal_settings.deleted_at is null
            returning {seqColumn} - 1
            """);
        var nextNumber = (int)(await reserve.ExecuteScalarAsync([caller.CompanyUuid, tx.Now, caller.UserId, caller.TenantId], ct)
            ?? throw ProblemException.Internal());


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

        var issue = await ReserveGoodsAsync(tx, caller, "sales_order", saleId, saleCode,
            buildCtx, req, ct, cscId?.ToString(CultureInfo.InvariantCulture), cscToken);
        await tx.CommitAsync(ct);
        return issue;
    }
}
