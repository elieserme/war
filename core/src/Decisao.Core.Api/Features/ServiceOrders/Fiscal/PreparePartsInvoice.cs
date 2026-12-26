using Decisao.Core.Api.Features.Finance;
using Decisao.Core.Api.Features.Fiscal;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    // Commit the reservation before calling the worker so network latency never holds database locks.
    private static async Task<FiscalDocumentsEndpoints.GoodsIssue> PreparePartsInvoiceAsync(
        DbSession db, CallerContext caller, Guid id, EmitFiscalRequest req, CancellationToken ct)
    {
        await using var prepTx = await db.BeginWriteAsync(caller, ct);
        string orderCode;
        string legalName, taxRegime, nfeEnv, opNature, cfopInt, cfopInter;
        string? ie, street, num, district, city, cityIbge, state, zip, addInfo;
        short nfeSeries;

        {
            var fsCmd = prepTx.Sql("""
                select c.legal_name, c.tax_regime, c.state_registration, c.street, c.number, c.district,
                       c.city, c.city_ibge_code, c.state, c.zip_code,
                       coalesce(fs.nfe_environment, 'homologacao'), coalesce(fs.nfe_series, 1),
                       coalesce(fs.nfe_operation_nature, 'Venda de mercadoria'),
                       coalesce(fs.nfe_cfop_internal, '5102'), coalesce(fs.nfe_cfop_interstate, '6102'),
                       fs.nfe_additional_info
                from company c
                left join fiscal_settings fs on fs.company_uuid = c.company_uuid
                where c.id = $1
                for update of c
                """);
            await using var r = await fsCmd.ExecuteReaderAsync([caller.CompanyId], cancellationToken: ct);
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
        }

        var environment = string.IsNullOrWhiteSpace(req.Environment) ? nfeEnv : req.Environment.Trim();
        if (environment is not ("homologacao" or "producao"))
            throw ProblemException.Invalid("environment", "Ambiente deve ser 'homologacao' ou 'producao'.");

        var production = environment == "producao";

        string soStatus, customerName;
        string? customerDoc, customerState, customerNotes;
        Guid storeId;
        Guid? technicianId, attendantId;

        {
            var soCmd = prepTx.Sql("""
                select so.code, so.status, so.store_id, so.technician_id, so.attendant_id,
                       so.customer_notes, p.name, p.document,
                       (select a.state from active_partner_address a
                        where a.company_uuid = p.company_uuid and a.partner_id = p.id
                        order by a.is_default desc, a.id limit 1)
                from active_service_order so
                join active_partner p on p.company_uuid = so.company_uuid and p.id = so.customer_id
                where so.tenant_id = $1 and so.company_uuid = $2
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                  and so.id = $3
                """);
            await using var r = await soCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, id], cancellationToken: ct);
            if (!await r.ReadAsync(ct))
                throw ProblemException.NotFound("Ordem de serviço");
            orderCode = r.GetString(0);
            soStatus = r.GetString(1);
            storeId = r.GetGuid(2);
            technicianId = r.IsDBNull(3) ? null : r.GetGuid(3);
            attendantId = r.IsDBNull(4) ? null : r.GetGuid(4);
            customerNotes = r.IsDBNull(5) ? null : r.GetString(5);
            customerName = r.GetString(6);
            customerDoc = r.IsDBNull(7) ? null : r.GetString(7);
            customerState = r.IsDBNull(8) ? null : r.GetString(8);
        }

        caller.RequireStoreAccess(storeId);
        if (!caller.Can(ViewAllPermission) && technicianId != caller.UserId && attendantId != caller.UserId)
            throw ProblemException.NotFound("Ordem de serviço");

        if (soStatus == "cancelled")
            throw ProblemException.Conflict("service_order_cancelled", "Não é possível emitir NF-e para uma ordem de serviço cancelada.");

        var partItems = new List<NfeItemBuildData>();
        var partsTotal = 0m;
        {
            var itemsCmd = prepTx.Sql("""
                select p.sku, soi.description, p.ncm, p.cfop_default, coalesce(u.code, 'UN'),
                       soi.quantity, soi.unit_price, soi.discount_amount, soi.total,
                       coalesce(p.origin, 0), p.cst_csosn
                from active_service_order_item soi
                join active_product p on p.company_uuid = soi.company_uuid and p.id = soi.product_id
                left join active_unit u on u.company_uuid = p.company_uuid and u.id = p.unit_id
                where soi.tenant_id = $1 and soi.company_uuid = $2
                  and exists (select 1 from public.company where tenant_id = $1 and company_uuid = $2 and deleted_at is null)
                  and soi.service_order_id = $3 and soi.kind = 'product'
                order by soi.line, soi.id
                """);
            await using var ir = await itemsCmd.ExecuteReaderAsync([caller.TenantId, caller.CompanyUuid, id], cancellationToken: ct);
            while (await ir.ReadAsync(ct))
            {
                partsTotal += ir.GetDecimal(8);
                partItems.Add(new NfeItemBuildData(
                    Sku: ir.IsDBNull(0) ? null : ir.GetString(0),
                    Description: ir.GetString(1),
                    Ncm: ir.IsDBNull(2) ? null : ir.GetString(2),
                    Cfop: ir.IsDBNull(3) ? null : ir.GetString(3),
                    Unit: ir.IsDBNull(4) ? "UN" : ir.GetString(4),
                    Quantity: ir.GetDecimal(5),
                    UnitPrice: ir.GetDecimal(6),
                    DiscountAmount: ir.GetDecimal(7),
                    Origin: ir.GetInt16(9),
                    CstCsosn: ir.IsDBNull(10) ? null : ir.GetString(10)));
            }
        }

        if (partItems.Count == 0)
            throw ProblemException.BadRequest("A ordem de serviço não possui peças (produtos) para emissão de NF-e.");

        // Concurrent issuers must advance the stored value, even when settings are first created.
        var seqCol = production ? "nfe_next_number_producao" : "nfe_next_number_homologacao";
        var reserve = prepTx.Sql($"""
            insert into fiscal_settings (company_uuid, {seqCol}, created_at, created_by, updated_at, updated_by)
            values (public.core_company($1), 2, $2, $3, $2, $3)
            on conflict (company_uuid) do update
            set {seqCol} = fiscal_settings.{seqCol} + 1, updated_at = $2, updated_by = $3
            returning {seqCol} - 1
            """);
        var nextNumber = (int)(await reserve.ExecuteScalarAsync([caller.CompanyId, prepTx.Now, caller.UserId], ct)
            ?? throw ProblemException.Internal());



        var buildCtx = new NfeBuildContext(
            Model: 55,
            Production: production,
            Series: nfeSeries,
            Number: nextNumber,
            IssuedAt: prepTx.Now,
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
            CustomerDocument: customerDoc,
            CustomerName: customerName,
            CustomerState: customerState,
            TotalAmount: FinanceLedgerService.Scale2(partsTotal),
            AdditionalInfo: req.Notes ?? addInfo ?? customerNotes ?? $"Peças aplicadas na OS {orderCode}",
            Items: partItems);
        var issue = await FiscalDocumentsEndpoints.ReserveGoodsAsync(prepTx, caller, "service_order", id,
            orderCode, buildCtx, req, ct);
        await prepTx.CommitAsync(ct);
        return issue;
    }
}
