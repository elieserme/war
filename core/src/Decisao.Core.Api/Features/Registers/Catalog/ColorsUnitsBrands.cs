using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Registers;

public static partial class RegistersEndpoints
{
    public static readonly ResourceSpec ColorSpec = new()
    {
        Entity = "Color",
        Table = "color",
        RowSecurity = true,
        Permission = "colors",
        Fields =
        [
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255, Transform: TrimUpper),
            new("rgb", "rgb", ColumnKind.Text, Pattern: "#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})"),
        ],
        SearchJsonFields = ["name"]
    };

    public static readonly ResourceSpec UnitSpec = new()
    {
        Entity = "Unit",
        Table = "unit",
        RowSecurity = true,
        Permission = "units",
        Fields =
        [
            new("code", "code", ColumnKind.Text, NotBlank: true, MaxLength: 10, Transform: TrimUpper),
            new("description", "description", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("decimals", "decimals", ColumnKind.SmallInt, MinValue: 0, MaxValue: 4, DefaultValue: (short)0),
        ],
        SearchJsonFields = ["code", "description"]
    };

    public static readonly ResourceSpec BrandSpec = new()
    {
        Entity = "Brand",
        Table = "brand",
        RowSecurity = true,
        Permission = "brands",
        Fields = [new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255, Transform: TrimUpper)],
        Children =
        [
            new("models", "brand_model", "brand_id", "position, id",
                [new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255, Transform: TrimUpper)])
        ],
        SearchJsonFields = []
    };
}
