using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Fiscal;
using Decisao.Nfce;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Fiscal;

internal sealed record InvalidationInput(Guid Id,int Year,int First,int Last,string Reason,Guid[] Reservations);

internal sealed partial class FiscalService
{
    /// <summary>Identifies numbers unavailable for invalidation.</summary>
    private Task<bool> BlockedNumber(Guid store,NumberReservation ticket) =>
        Rows<NumberInvalidation>(store).AnyAsync(x => x.SeriesId == ticket.SeriesId &&
            x.First <= ticket.Number && x.Last >= ticket.Number,Ct);

    private sealed record Slot(int Number,Guid? DocumentId,int? Year,string Status,Guid? InvalidationId);

    // Scan bounded windows even when a terminal delivers a very large number out of order.
    /// <summary>Loads the status of each number in the requested series interval.</summary>
    private async Task<Slot[]> Window(Guid store,NumberSeries series,int first,int last)
    {
        if (last < first) return [];
        var docs = Rows<LocalDocument>(store);
        var jobs = Rows<FiscalDispatch>(store);
        var reservations = await Rows<NumberReservation>(store).Where(x => x.SeriesId == series.Id &&
            x.Number >= first && x.Number <= last).Select(x => new { x.Number,x.DocumentId,x.ReservedAt,
                status = docs.Where(d => d.Id == x.DocumentId).Select(d => d.Status).FirstOrDefault(),
                sent = jobs.Any(j => j.DocumentId == x.DocumentId) }).ToDictionaryAsync(x => x.Number,Ct);
        var blocked = await Rows<NumberInvalidation>(store).Where(x => x.SeriesId == series.Id &&
            x.First <= last && x.Last >= first).Select(x => new { x.First,x.Last,x.Id,x.Status }).ToArrayAsync(Ct);
        var zone = Regions.Zone("SP","3550308");
        var result = new List<Slot>();
        foreach (var number in Enumerable.Range(first,last-first+1))
        {
            if (blocked.FirstOrDefault(x => x.First <= number && number <= x.Last) is { } request)
                result.Add(new(number,null,null,request.Status,request.Id));
            else if (!reservations.TryGetValue(number,out var ticket))
                result.Add(new(number,null,null,series.TerminalId.HasValue ? "awaiting_terminal" : "missing",null));
            else if (!series.TerminalId.HasValue && !ticket.sent && ticket.status is null or "abandoned")
                result.Add(new(number,ticket.DocumentId,TimeZoneInfo.ConvertTimeFromUtc(ticket.ReservedAt,zone).Year,
                    ticket.status ?? "reserved",null));
        }
        return result.ToArray();
    }

    /// <summary>Resolves the retail numbering series in the current store.</summary>
    private async Task<NumberSeries?> RetailSeries(Guid store,Guid id) =>
        await Rows<NumberSeries>(store).SingleOrDefaultAsync(x => x.Id == id && x.Model == 65 &&
            x.Environment == "homologation",Ct);

    /// <summary>Lists numbering gaps while distinguishing outstanding terminal documents.</summary>
    internal async Task<IResult> Gaps(Guid store,Guid id,int after)
    {
        if (await Check(store,"read") is { } error) return error;
        if (after is < 0 or > 999999999) return Error(422,"invalid_cursor");
        if (await RetailSeries(store,id) is not { } series) return Missing();
        var last = Math.Min(series.LastNumber,after+1000);
        var items = await Window(store,series,after+1,last);
        return Results.Ok(new { series.Id,series.Series,series.TerminalId,series.LastNumber,items,
            next = last < series.LastNumber ? (int?)last : null });
    }

    /// <summary>Checks the requested range before queuing a numbering invalidation.</summary>
    internal async Task<IResult> Invalidate(Guid store,Guid id,InvalidationInput input)
    {
        if (await Check(store,"manage") is { } error) return error;
        if (!Ids.IsV7(input.Id) || input.First is < 1 or > 999999999 || input.Last < input.First ||
            input.Last > 999999999 || input.Last-input.First >= 1000 || input.Year is < 2000 or > 2099 ||
            input.Reservations is not { Length: <= 1000 } || input.Reason is not { Length: >= 15 and <= 255 } reason ||
            reason.Trim() != reason || reason.Any(char.IsControl)) return Error(422,"invalid_invalidation");
        var request = JsonSerializer.Serialize(input,Wire);
        if (await Rows<NumberInvalidation>(store).SingleOrDefaultAsync(x => x.Id == input.Id,Ct) is { } prior)
            return prior.SeriesId == id && prior.ActorId == db.Scope.ActorId && prior.Request == request
                ? Results.Ok(new { prior.Id,prior.Status }) : Error(409,"invalidation_conflict");
        if (await RetailSeries(store,id) is not { } series) return Missing();
        if (series.TerminalId != null) return Error(409,"terminal_owned_series");
        if (input.Last > series.LastNumber) return Error(409,"unallocated_numbers");
        var issuer = await Rows<Issuer>(store).SingleAsync(Ct);
        if (issuer.State != "SP") return Error(422,"unsupported_invalidation_state");
        var slots = await Window(store,series,input.First,input.Last);
        // Every central number is allocated transactionally. Missing history cannot establish its year.
        if (slots.Length != input.Last-input.First+1 || slots.Any(x => x.InvalidationId != null ||
            x.Year != input.Year || x.DocumentId == null) ||
            !slots.Select(x => x.DocumentId!.Value).SequenceEqual(input.Reservations))
            return Error(409,"numbers_not_available");
        string? xml = null;
        if (await WithCertificate(store,issuer.Cnpj,(cert,key) =>
        {
            xml = NfeWriter.Invalidate(issuer.Cnpj,input.Year,series.Series,input.First,input.Last,reason,cert,key);
            return null;
        }) is { } failure) return failure;
        var row = new NumberInvalidation { TenantId = Tenant,CompanyId = CompanyId,StoreId = store,
            Id = input.Id,ActorId = db.Scope.ActorId,SeriesId = id,Series = series.Series,Cnpj = issuer.Cnpj,
            Year = input.Year,First = input.First,Last = input.Last,Request = request,SignedXml = xml!,Digest = Digest(xml!) };
        db.Add(row);
        return Results.Json(new { row.Id,row.Status },statusCode:202);
    }

    /// <summary>Returns the recorded state of the invalidation request.</summary>
    internal async Task<IResult> Invalidation(Guid store,Guid id,Guid requestId)
    {
        if (await Check(store,"read") is { } error) return error;
        var row = await Rows<NumberInvalidation>(store).SingleOrDefaultAsync(x => x.SeriesId == id && x.Id == requestId,Ct);
        if (row == null) return Missing();
        return Results.Ok(new { row.Id,row.SeriesId,row.Series,row.Year,row.First,row.Last,row.Status,row.Code,
            row.ActorId,row.CreatedAt,row.StartedAt,row.Protocol,row.SignedXml,row.Digest,row.ReplyXml,environment = "homologation" });
    }
}
