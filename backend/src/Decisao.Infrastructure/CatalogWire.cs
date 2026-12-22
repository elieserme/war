using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Decisao.Domain.Commercial;

namespace Decisao.Infrastructure;

internal static class CatalogWire
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>Resolves the synchronization entity name for a catalog row.</summary>
    public static string Name(Type type) => JsonNamingPolicy.SnakeCaseLower.ConvertName(type.Name);

    /// <summary>Builds the wire representation of a catalog record.</summary>
    public static JsonObject Render(object row, bool cost)
    {
        var json = JsonSerializer.SerializeToNode(row, row.GetType(), Web)!.AsObject();
        foreach (var field in json.ToArray())
        {
            if (field.Key is not ("costPrice" or "averageCost" or "salePrice" or "promoPrice" or "markupPercent"
                or "minStock" or "maxStock" or "weightKg" or "widthCm" or "heightCm" or "depthCm" or "factor"
                or "minQuantity" or "amount" or "discountPercent" or "creditLimit" or "quantity" or "baseQuantity"
                or "feePercent" or "unitPrice" or "total")) continue;
            if (field.Value is not JsonValue value || !value.TryGetValue<decimal>(out var number)) continue;
            var name = char.ToUpperInvariant(field.Key[0]) + field.Key[1..];
            json[field.Key] = number.ToString("F" + Scales.Digits(name), CultureInfo.InvariantCulture);
        }
        if (!cost && row is Product) HideCost(json);
        return json;
    }

    /// <summary>Removes restricted cost fields before delivery to the client.</summary>
    public static void HideCost(JsonObject json) =>
        json["costPrice"] = json["averageCost"] = json["markupPercent"] = null;

    /// <summary>Builds a catalog change for downstream synchronization.</summary>
    public static CatalogChange Change(CatalogRow row) => new()
    {
        TenantId = row.TenantId, CompanyId = row.CompanyId,
        Entity = Name(row.GetType()), RecordId = row.Id, StoreId = (row as Price)?.StoreId,
        Payload = row.Deleted || row is Partner { IsCustomer: false } ? null : Render(row, true).ToJsonString()
    };
}
