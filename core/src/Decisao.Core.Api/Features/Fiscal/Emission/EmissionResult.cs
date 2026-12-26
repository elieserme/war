using System.Text.Json.Nodes;
using Decisao.Core.Api.Infrastructure.Data;

namespace Decisao.Core.Api.Features.Fiscal;

public static partial class FiscalParityEndpoints
{
    // Issuance and subsequent lookups share the same decimal and message contract.
    internal static async Task<JsonObject> LoadEmissionResultAsync(
        DbSession db, string companyId, Guid id, CancellationToken ct) =>
        BuildDocumentView(await LoadDocumentRowAsync(db, companyId, id, ct));
}
