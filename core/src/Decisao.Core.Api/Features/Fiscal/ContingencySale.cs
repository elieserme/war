using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Fiscal;

public sealed record ContingencyTender(string Code, decimal Received, bool Deferred, string? Brand, string? Authorization);

public sealed record ContingencySale(string Cpf, decimal Total, TerminalProduct[] Items, List<ContingencyTender> Tenders, long RuleRevision)
{
    internal static ProblemException Invalid() =>
        ProblemException.Conflict("offline_source_mismatch", "Confira a venda offline, o emitente e os pagamentos.");

    internal static async Task<ContingencySale> LoadAsync(DbWriteTx tx, CallerContext caller, Guid storeId,
        ContingencyInput note, CancellationToken ct)
    {
        await using var sale = tx.CreateCommand("""
            select coalesce(customer_document,''), total, general_discount_amount
            from sales_order o
            where o.tenant_id = $1 and o.company_uuid = $2 and o.store_id = $3 and o.id = $4
              and seller_id = $5 and channel in ('mobile','desktop') and status = 'completed'
              and abs(extract(epoch from offline_at - $6::timestamptz)) <= 300 and deleted_at is null
              and service_order_id is null and freight_amount = 0 and other_amount = 0 and total > 0
              and not exists (select 1 from fiscal_document d where d.tenant_id = $1 and d.company_uuid = $2
                  and d.source_type = 'sales_order' and d.source_id = $4 and d.environment = 'homologacao'
                  and d.kind in ('nfe','nfce') and d.status not in ('cancelled','rejected','error') and d.deleted_at is null)
            for update of o
            """);
        EstablishmentProfile.BindStore(sale, caller, storeId);
        sale.Parameters.AddWithValue(note.SaleId);
        sale.Parameters.AddWithValue(caller.UserId);
        sale.Parameters.AddWithValue(note.IssuedAt.ToUniversalTime());
        string cpf;
        decimal total, general;
        await using (var r = await sale.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) throw Invalid();
            cpf = r.GetString(0);
            total = r.GetDecimal(1);
            general = r.GetDecimal(2);
            if (cpf.Length > 0 && !DocumentValidator.IsValidCpf(cpf)) throw Invalid();
        }

        return await CaptureAsync(tx, caller, storeId, note.SaleId, DateOnly.FromDateTime(note.IssuedAt.Date),
            note.Revision, cpf, total, general, note.Payments, ct);
    }

    internal static async Task<ContingencySale> CaptureAsync(DbWriteTx tx, CallerContext caller, Guid storeId,
        Guid saleId, DateOnly day, int revision, string cpf, decimal total, decimal general,
        ContingencyPayment[]? payments, CancellationToken ct, bool central = false)
    {
        await using var items = tx.CreateCommand("""
            select product_id, quantity, unit_price, discount_amount, total, description
            from sales_order_item where tenant_id = $1 and company_uuid = $2 and sales_order_id = $3
              and deleted_at is null order by line, id limit 501
            """);
        items.Parameters.AddWithValue(caller.TenantId);
        items.Parameters.AddWithValue(caller.CompanyUuid);
        items.Parameters.AddWithValue(saleId);
        var lines = new List<(Guid Id, decimal Quantity, decimal Price, decimal Discount, decimal Net, string Name)>();
        await using (var r = await items.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                lines.Add((r.GetGuid(0), r.GetDecimal(1), r.GetDecimal(2), r.GetDecimal(3), r.GetDecimal(4), r.GetString(5)));
        if (lines.Count is 0 or > 500 || lines.Sum(l => l.Net) != total + general) throw Invalid();
        var catalog = await TerminalCatalog.LoadAsync(tx.Connection, tx.Transaction, caller, storeId,
            lines.Select(l => l.Id).Distinct().ToArray(), day, ct);
        if (catalog.Revision != revision) throw Invalid();

        // Both terminals allocate the general discount by rounding the cumulative share.
        decimal cumulative = 0, previous = 0;
        var products = new List<TerminalProduct>();
        foreach (var line in lines)
        {
            if (!catalog.Items.TryGetValue(line.Id, out var p) || p.Name != line.Name ||
                Math.Round(line.Quantity * line.Price, 2, MidpointRounding.AwayFromZero) != line.Net + line.Discount)
                throw Invalid();
            cumulative += line.Net;
            var target = Math.Round(general * cumulative / (total + general), 2, MidpointRounding.AwayFromZero);
            products.Add(p with { Price = line.Price, Quantity = line.Quantity, Discount = line.Discount + target - previous });
            previous = target;
        }
        return new(cpf, total, [.. products], await PaymentsAsync(tx, caller, saleId, payments, total, central, ct), catalog.RuleRevision);
    }

    private static async Task<List<ContingencyTender>> PaymentsAsync(DbWriteTx tx, CallerContext caller,
        Guid saleId, ContingencyPayment[]? input, decimal total, bool central, CancellationToken ct)
    {
        ProblemException InvalidPayment() => central
            ? new ProblemException(422, "unsupported_nfe_payment", "Pagamento inválido", "Confira os pagamentos da venda.")
            : Invalid();
        await using var cmd = tx.CreateCommand("""
            select p.id, m.kind, p.amount, coalesce(p.received_amount,p.amount), p.installments,
                   p.card_brand, p.authorization_code, p.pix_txid
            from sales_order_payment p
            join payment_method m on (m.tenant_id,m.company_uuid,m.id) = (p.tenant_id,p.company_uuid,p.payment_method_id)
            where p.tenant_id = $1 and p.company_uuid = $2 and p.sales_order_id = $3
              and p.deleted_at is null and m.deleted_at is null order by p.id
            """);
        cmd.Parameters.AddWithValue(caller.TenantId);
        cmd.Parameters.AddWithValue(caller.CompanyUuid);
        cmd.Parameters.AddWithValue(saleId);
        var payments = new List<ContingencyTender>();
        var details = (input ?? []).ToList();
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
        {
            var id = r.GetGuid(0);
            var code = r.GetString(1) switch
            {
                "cash" => "01", "pix" => "20", "credit_card" => "03", "debit_card" => "04",
                "store_credit" => "05", "bank_slip" => "15", _ => throw InvalidPayment()
            };
            var card = code is "03" or "04";
            if ((card || code == "20") &&
                !details.Remove(new(id, card ? null : "static", card ? 2 : null, null))) throw InvalidPayment();
            var amount = r.GetDecimal(2);
            var received = r.GetDecimal(3);
            if (received < amount || code != "01" && received != amount || !r.IsDBNull(7)) throw InvalidPayment();
            payments.Add(new(code, received, code is "05" or "15" || r.GetInt16(4) > 1,
                card && !r.IsDBNull(5) ? r.GetString(5) : null, card && !r.IsDBNull(6) ? r.GetString(6) : null));
            total -= amount;
        }
        if (payments.Count is 0 or > 50 || total != 0 || details.Count != 0) throw InvalidPayment();
        return payments;
    }
}
