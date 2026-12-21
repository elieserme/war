using System.Net.Http.Json;

namespace Decisao.Nfce;

public sealed record ArchiveReceipt(Guid Id,Guid SaleId,string Digest,string Status);

public static class Handoff
{
    // Call only after the commercial sale has been acknowledged by the same company.
    /// <summary>Transfers the archived note and acknowledges it only after matching the server digest.</summary>
    public static async Task<ArchiveReceipt> TransferAsync(this OfflineRegister register,HttpClient client,
        Guid saleId,CancellationToken cancellationToken = default)
    {
        var note = register.Pending().SingleOrDefault(n => n.SaleId == saleId)
            ?? throw new InvalidOperationException("No pending note in the current batch");
        var path = $"/v1/fiscal/establishments/{register.StoreId}/homologation/nfce/contingencies";
        using var result = await client.PostAsJsonAsync(path,note,cancellationToken);
        result.EnsureSuccessStatusCode();
        var receipt = await result.Content.ReadFromJsonAsync<ArchiveReceipt>(cancellationToken);
        // HTTP success alone cannot release a pending number. The receipt must identify this exact archived sale.
        if (receipt == null || receipt.Id != note.Id || receipt.SaleId != note.SaleId || receipt.Status != "validated" ||
            receipt.Digest != note.Digest || !register.Acknowledge(saleId,receipt.Digest))
            throw new InvalidDataException("Offline handoff not confirmed");
        return receipt;
    }
}
