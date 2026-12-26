using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Registers;

public static partial class RegistersEndpoints
{
    public static readonly ResourceSpec CostCenterSpec = new()
    {
        Entity = "CostCenter",
        Table = "cost_center",
        RowSecurity = true,
        Permission = "cost_centers",
        Fields =
        [
            new("code", "code", ColumnKind.Text, MaxLength: 50),
            new("name", "name", ColumnKind.Text, NotBlank: true, MaxLength: 255),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["code", "name"]
    };
}
