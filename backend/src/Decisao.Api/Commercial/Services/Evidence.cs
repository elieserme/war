using System.Text.Json;
using Decisao.Domain;
using Decisao.Domain.Commercial;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Commercial;

internal sealed partial class WorkOrderService
{
    /// <summary>Preserves evidence submitted against a work order that has since changed.</summary>
    private async Task<IResult> RetainConflict(WorkOrder w, string action, WorkAction body)
    {
        var payload = JsonSerializer.SerializeToUtf8Bytes(new { action, body });
        if (payload.Length > 500000) throw Invalid("body");
        var old = await Finance<WorkEvidence>().SingleOrDefaultAsync(x => x.Id == body.Id,Ct);
        if (old == null)
            Book(new WorkEvidence { Id = body.Id!.Value, WorkOrderId = w.Id, ActorId = db.Scope.ActorId, Kind = "conflict",
                Revision = body.Revision!.Value, MediaType = "application/json", Content = payload });
        else if (old.WorkOrderId != w.Id || old.ActorId != db.Scope.ActorId || !old.Content.SequenceEqual(payload))
            throw Conflict("operation_conflict");
        return Results.Json(new { id = body.Id, serviceOrderId = w.Id, w.Status, reconciliationRequired = true },statusCode:202);
    }

    /// <summary>Projects evidence metadata without embedding the attachment.</summary>
    private static object EvidenceView(WorkEvidence e) => new { e.Id, serviceOrderId = e.WorkOrderId, e.CreatedAt,
        e.Revision, e.Kind, e.MediaType, url = $"/v1/service-orders/{e.WorkOrderId}/attachments/{e.Id}" };

    /// <summary>Validates and records work order evidence under its operation identity.</summary>
    internal async Task<IResult> AddEvidence(Guid id, bool signature)
    {
        Require("service_orders.update");
        if (!http.Request.HasFormContentType || http.Request.ContentLength > 5_500_000) throw Invalid("file");
        var form = await http.Request.ReadFormAsync(Ct);
        var file = form.Files.GetFile("file") ?? throw Invalid("file");
        if (file.Length is < 8 or > 5_000_000) throw Invalid("file");
        var kind = form["kind"].FirstOrDefault() ?? Query("kind") ?? "photo";
        if (signature ? kind is not ("customer" or "technician") : kind is not ("photo" or "before" or "after" or "equipment"))
            throw Invalid("kind");
        using var stream = new MemoryStream();
        await file.CopyToAsync(stream,Ct);
        var bytes = stream.ToArray();
        var media = bytes.AsSpan().StartsWith(new byte[] { 137,80,78,71,13,10,26,10 }) ? "image/png" :
            bytes.AsSpan().StartsWith(new byte[] { 255,216,255 }) ? "image/jpeg" : throw Invalid("file");
        await Lock();
        var w = await Job(id);
        var key = form["id"].FirstOrDefault();
        var fileId = key == null ? Ids.New() : Guid.TryParse(key,out var parsed) && Ids.IsV7(parsed) ? parsed : throw Invalid("id");
        if (await Finance<WorkEvidence>().SingleOrDefaultAsync(x => x.Id == fileId,Ct) is { } old)
        {
            if (old.WorkOrderId != id || old.ActorId != db.Scope.ActorId || (old.Kind != kind && (old.Kind != "conflict_photo" || signature)) || !old.Content.SequenceEqual(bytes))
                throw Conflict("operation_conflict");
            return Results.Json(EvidenceView(old), statusCode: old.Kind == "conflict_photo" ? 202 : 200);
        }
        if (w.Status is "cancelled" or "delivered")
        {
            if (signature || key == null) throw Conflict();
            Require("service_orders.offline");
            kind = "conflict_photo";
        }
        var row = Book(new WorkEvidence { Id = fileId, WorkOrderId = w.Id, ActorId = db.Scope.ActorId, Revision = w.Revision,
            MediaType = media, Kind = kind, Content = bytes });
        return Results.Json(EvidenceView(row), statusCode: kind == "conflict_photo" ? 202 : 201);
    }

    /// <summary>Retrieves evidence under the caller's work order access.</summary>
    internal async Task<IResult> Evidence(Guid id, Guid? file = null, bool conflicts = false)
    {
        Require("service_orders.read");
        await Job(id);
        var q = Finance<WorkEvidence>().Where(x => x.WorkOrderId == id);
        if (file.HasValue)
        {
            var row = await q.SingleOrDefaultAsync(x => x.Id == file,Ct) ?? throw Missing();
            if (row.Kind.StartsWith("conflict",StringComparison.Ordinal)) Require("service_orders.audit");
            http.Response.Headers.CacheControl = "no-store";
            return Results.File(row.Content,row.MediaType,"evidence-" + row.Id);
        }
        if (conflicts) Require("service_orders.audit");
        var rows = await QueryPageAsync(q.Where(x => x.Kind.StartsWith("conflict") == conflicts).OrderBy(x => x.CreatedAt)
            .Select(x => new WorkEvidence { Id = x.Id, WorkOrderId = x.WorkOrderId, CreatedAt = x.CreatedAt,
                Revision = x.Revision, Kind = x.Kind, MediaType = x.MediaType }));
        return Results.Ok(rows.Select(EvidenceView));
    }
}
