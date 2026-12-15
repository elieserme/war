using Decisao.Api.Infrastructure.Persistence;
using Decisao.Api.Infrastructure.Storage;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Infrastructure.Jobs;

/// <summary>What one run of the cleanup of the storage saw and did</summary>
/// <param name="Listed">Objects listed under the known prefixes</param>
/// <param name="Deleted">Unreferenced objects older than a day, deleted</param>
/// <param name="Held">Unreferenced objects of the groups the guard held back</param>
/// <param name="Unknown">Objects under a prefix whose owner is not known (left alone)</param>
public sealed record OrphanReport(int Listed, int Deleted, int Held, int Unknown);

/// <summary>
/// The cleanup of the storage (docs/02 §9.5): once a day, the objects no row refers to any more
/// are deleted. A failed delete after a commit, an upload whose transaction failed after the
/// request was cut, a removed user's avatar: they all leave files behind.
///
/// What counts as a reference: every column that keeps a key (and the thumbnail of each), and
/// every text of the snapshot of a record in the trash (a DEL revision), so restoring it finds its
/// image. Only the prefixes whose owner is known are touched: a company that still exists
/// ({cnpj}/...), the users' avatars (users/...) and the platform's fiscal documents
/// (platform/...). The files of a company that was removed go with it (Retention), and a prefix
/// nobody knows is left alone.
/// </summary>
public static class StorageCleanup
{
    /// <summary>The advisory lock of the cleanup of the storage</summary>
    public const long StorageLock = 1007;

    /// <summary>A younger object may belong to an upload whose transaction has not committed</summary>
    public static readonly TimeSpan OrphanAge = TimeSpan.FromHours(24);

    // A group whose unreferenced objects pass this share of its files (and GuardMin of them) is
    // left alone and logged: a fault in the references must never empty a bucket
    private const double GuardShare = 0.5;
    private const int GuardMin = 20;

    /// <summary>Runs the cleanup; null when another replica holds the lock</summary>
    public static async Task<OrphanReport?> Run(AppDbContext db, IObjectStorage storage, ILogger log, DateTime now, CancellationToken ct = default)
    {
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        if (!await db.Database.SqlQuery<bool>($"select pg_try_advisory_xact_lock({StorageLock}) as \"Value\"").SingleAsync(ct))
        {
            return null;
        }
        // The objects are listed before the references are read: an object written in between is
        // younger than OrphanAge, and one referenced in between is seen as referenced
        var companies = (await db.Database.SqlQuery<string>($"select id as \"Value\" from company").ToListAsync(ct)).ToHashSet(StringComparer.Ordinal);
        var groups = new Dictionary<string, List<(string Key, DateTime Modified)>>(StringComparer.Ordinal);
        int listed = 0, deleted = 0, held = 0, unknown = 0;
        await foreach (var o in storage.List("", ct))
        {
            var slash = o.Key.IndexOf('/');
            var owner = slash < 0 ? "" : o.Key[..slash];
            if (slash < 0 || !(companies.Contains(owner) || owner is "users" or "platform"))
            {
                unknown++;
                continue;
            }
            listed++;
            if (!groups.TryGetValue(owner, out var list))
            {
                groups[owner] = list = [];
            }
            list.Add(o);
        }
        var referenced = new HashSet<string>(StringComparer.Ordinal);
        void Collect(List<string> keys)
        {
            foreach (var key in keys)
            {
                referenced.Add(key);
                referenced.Add(ImageUrls.ThumbnailKey(key));
            }
        }
        // The global tables, then each company with files
        Collect(await db.Database.SqlQuery<string>($"""
            select k as "Value" from (
                select logo_path as k from company
                union all select avatar_path from custom_user
                union all select xml_path from platform_fiscal_document
                union all select pdf_path from platform_fiscal_document
                union all select storage_key from support_attachment
            ) refs where k is not null
            """).ToListAsync(ct));
        foreach (var tenant in groups.Keys.Where(companies.Contains))
        {
            // Every key of the company's tables, then the texts with a slash of the snapshots of its
            // deleted records (the trash)
            Collect(await db.Database.SqlQuery<string>($"""
                select k as "Value" from (
                    select path as k from attachment where tenant_id = {tenant}
                    union all select thumb_path from attachment where tenant_id = {tenant}
                    union all select xml_path from fiscal_document where tenant_id = {tenant}
                    union all select pdf_path from fiscal_document where tenant_id = {tenant}
                    union all select xml_path from fiscal_event where tenant_id = {tenant}
                    union all select pdf_path from fiscal_event where tenant_id = {tenant}
                    union all select image_path from product where tenant_id = {tenant}
                    union all select image_path from product_category where tenant_id = {tenant}
                    union all select image_path from store where tenant_id = {tenant}
                    union all select path from product_image where tenant_id = {tenant}
                    union all select customer_signature_path from service_order where tenant_id = {tenant}
                    union all select technician_signature_path from service_order where tenant_id = {tenant}
                    union all select v #>> array[]::text[] from audit_record r, jsonb_path_query(r.data, 'strict $.**') v
                        where r.tenant_id = {tenant} and r.rev_type = 2 and jsonb_typeof(v) = 'string' and (v #>> array[]::text[]) like '%/%'
                ) refs where k is not null
                """).ToListAsync(ct));
        }
        var cutoff = now - OrphanAge;
        foreach (var (owner, objects) in groups)
        {
            var orphans = objects.Where(o => !referenced.Contains(o.Key) && o.Modified < cutoff).Select(o => o.Key).ToList();
            if (orphans.Count >= GuardMin && orphans.Count > GuardShare * objects.Count)
            {
                log.LogWarning("Storage cleanup held back: too many unreferenced files of {Owner}: {Orphans} of {Files}", owner, orphans.Count,
                    objects.Count);
                held += orphans.Count;
                continue;
            }
            foreach (var key in orphans)
            {
                await storage.Delete(key, ct);
                deleted++;
            }
        }
        if (deleted > 0 || held > 0)
        {
            log.LogInformation("Storage cleanup: {Listed} listed, {Deleted} deleted, {Held} held, {Unknown} unknown", listed, deleted, held, unknown);
        }
        await tx.CommitAsync(ct);
        return new OrphanReport(listed, deleted, held, unknown);
    }
}
