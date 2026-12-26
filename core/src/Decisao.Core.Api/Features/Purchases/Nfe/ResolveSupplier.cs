using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Purchases;

public static partial class PurchasesParityEndpoints
{
    private static readonly HashSet<string> ValidBrazilianStates = new(StringComparer.Ordinal)
    {
        "AC","AL","AP","AM","BA","CE","DF","ES","GO","MA","MT","MS","MG","PA","PB","PR","PE","PI","RJ","RN","RS","RO","RR","SC","SP","SE","TO"
    };

    private static async Task<Guid> ResolveOrCreateSupplierAsync(
        DbWriteTx tx,
        CallerContext caller,
        Guid? givenSupplierId,
        ParsedNfeParty emit,
        CancellationToken ct)
    {
        if (givenSupplierId.HasValue)
            return givenSupplierId.Value;

        var document = emit.Document();
        {
            var lockCmd = tx.Sql(
            "select id from active_partner where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null) and document = $2 for update");
            if (await lockCmd.ExecuteScalarAsync([caller.CompanyId, document], ct) is Guid existingId)
            {
                var existing = await GenericCrudEngine.FindRecordAsync(
                    tx.Connection, tx.Transaction, caller.CompanyId, PartnersEndpoints.PartnerSpec, existingId, true, ct)!;
                if (existing is not null)
                {
                    if (existing.GetBool("isSupplier") && existing.GetBool("active"))
                        return existingId;

                    caller.Require("partners.update");
                    var updated = existing.Clone();
                    updated.Set("isSupplier", true);
                    updated.Set("active", true);
                    await GenericCrudEngine.UpdateRecordAsync(tx, existing, updated, ct);
                    return existingId;
                }
            }
        }

        caller.Require("partners.create");
        var partner = new CrudRecord(PartnersEndpoints.PartnerSpec);
        partner.Set("personType", document.Length == 11 ? "individual" : "company");
        partner.Set("document", document);
        partner.Set("name", LimitRunes(emit.Name, 255));
        partner.Set("tradeName", Optional(LimitRunes(emit.TradeName, 255)));
        partner.Set("stateRegistration", Optional(LimitRunes(emit.Ie, 30)));
        partner.Set("ieIndicator", string.IsNullOrWhiteSpace(emit.Ie) ? "non_contributor" : "contributor");
        var phone = DocumentValidator.DigitsOnly(emit.Phone);
        partner.Set("phone", phone.Length > 0 ? LimitRunes(phone, 20) : null);
        partner.Set("isCustomer", false);
        partner.Set("isSupplier", true);
        partner.Set("creditLimit", 0m);
        partner.Set("tags", Array.Empty<string>());
        partner.Set("active", true);

        var state = emit.State.Trim().ToUpperInvariant();
        if (emit.Street.Trim().Length > 0 && emit.City.Trim().Length > 0 && ValidBrazilianStates.Contains(state))
        {
            var addrSpec = PartnersEndpoints.PartnerSpec.Children[0];
            var addr = new ChildRow(addrSpec.Fields.Count);
            var zip = DocumentValidator.DigitsOnly(emit.ZipCode);
            var ibge = DocumentValidator.DigitsOnly(emit.CityCode);
            addr.Set(addrSpec, "kind", "main");
            addr.Set(addrSpec, "zipCode", zip.Length == 8 ? zip : null);
            addr.Set(addrSpec, "street", LimitRunes(emit.Street, 255));
            addr.Set(addrSpec, "number", Optional(LimitRunes(emit.Number, 20)));
            addr.Set(addrSpec, "complement", Optional(LimitRunes(emit.Complement, 255)));
            addr.Set(addrSpec, "district", Optional(LimitRunes(emit.District, 255)));
            addr.Set(addrSpec, "city", LimitRunes(emit.City, 255));
            addr.Set(addrSpec, "cityIbgeCode", ibge.Length == 7 ? ibge : null);
            addr.Set(addrSpec, "state", state);
            addr.Set(addrSpec, "country", "BR");
            addr.Set(addrSpec, "isDefault", true);
            partner.Children[0].Add(addr);
        }

        await PartnersEndpoints.PartnerSpec.Hooks.ValidateAsync(tx, caller, partner, null, ct);
        await GenericCrudEngine.InsertRecordAsync(tx, partner, ct);
        return partner.Id!.Value;
    }
}
