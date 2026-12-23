using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

internal static class DispatchRecovery
{
    public static async Task VerifyAsync(TestApi api, Session owner, SigningWorker worker,
        Guid tenant, Guid company, Guid document, string path, Func<Task<string>> run)
    {
        const string scope = " where tenant_id = $1 and company_uuid = $2 and document_id = $3";
        Assert.Equal("after", await api.Scalar<string>("select sync_generation from nfce_dispatch" + scope,
            tenant, company, document));

        // Neither the backup nor the terminal knows the outcome. A repeated enqueue must not
        // adopt the new generation or turn a lookup into another transmission.
        async Task RestoreAsync()
        {
            await api.Scalar<int>("""
                update nfce_dispatch set status='pending', attempts=0, next_attempt=now(),
                    checked_at=null, protocol=null, code=null, sync_generation='before'
                """ + scope, tenant, company, document);
            var replay = (await api.Post(path, new { }, owner)).Expect(200);
            Assert.Equal("pending", replay.S("status"));
            Assert.Equal("0", replay.S("attempts"));
            Assert.Null(replay["protocol"]);
        }

        await RestoreAsync();
        Assert.Equal(new[] { "authorized", "idle" }, (await Task.WhenAll(run(), run())).Order());
        var found = (await api.Get(path, owner)).Expect(200);
        Assert.Equal(worker.AcceptedProtocol, found.S("protocol"));
        Assert.Equal("1", found.S("attempts"));
        Assert.Equal(1, worker.Submissions);

        await RestoreAsync();
        worker.LookupUnavailable = true;
        Assert.Equal("review", await run());
        worker.LookupUnavailable = false;
        var uncertain = (await api.Get(path, owner)).Expect(200);
        Assert.Equal("exchange_failed", uncertain.S("code"));
        Assert.Null(uncertain["protocol"]);
        Assert.Null(uncertain["nextAttempt"]);
        Assert.Equal("idle", await run());

        worker.VerifyCancellationAfterBackup();
        await RestoreAsync();
        // Rows created before the migration have no generation.
        await api.Scalar<int>("update nfce_dispatch set sync_generation=null" + scope, tenant, company, document);
        Assert.Equal("review", await run());
        Assert.Equal("idle", await run());
        var disputed = (await api.Get(path, owner)).Expect(200);
        Assert.Equal("101", disputed.S("code"));
        Assert.False(disputed["canRecheck"]!.GetValue<bool>());
        (await api.Get(path + "/receipt", owner)).Expect(404);
        Assert.Equal(1, worker.Submissions);
        Assert.Equal(4, worker.Lookups);
    }

    public static async Task VerifyReservationAsync(TestApi api, Session owner, SigningWorker worker,
        Guid tenant, Guid company, Guid document, string path, object signing)
    {
        var calls = worker.Calls;
        var sent = worker.Submissions;
        var url = path + "/simulation/documents/" + document;
        var queue = path + "/homologation/dispatches/" + document;
        const string scope = " where tenant_id = $1 and company_uuid = $2 and id = $3";
        var number = await api.Scalar<int>("select number from nfce_contingency" + scope, tenant, company, document);
        var body = await api.Scalar<byte[]>("select body from nfce_contingency" + scope, tenant, company, document);
        Assert.Equal("after", await api.Scalar<string>("select sync_generation from nfce_contingency" + scope,
            tenant, company, document));
        // Model a legacy backup, then a snapshot taken by the original generation.
        foreach (var legacy in new[] { true, false })
        {
            await api.Scalar<int>("update nfce_contingency set sync_generation=case when $4 then null else 'before' end" +
                scope, tenant, company, document, legacy);
            var attempts = await Task.WhenAll(api.Post(url + "/events", signing, owner),
                api.Post(url + "/events", new { id = Guid.CreateVersion7(), action = "sign" }, owner));
            foreach (var attempt in attempts) attempt.Problem(409, "reservation_review_required");
            (await api.Get(url + "/xml", owner)).Expect(404);
            (await api.Post(queue, new { }, owner)).Problem(409, "validated_nfe_required");
            (await api.Get(queue, owner)).Expect(404);
        }
        Assert.Equal(number, await api.Scalar<int>("select number from nfce_contingency" + scope, tenant, company, document));
        Assert.Equal(body, await api.Scalar<byte[]>("select body from nfce_contingency" + scope, tenant, company, document));
        Assert.Equal(calls, worker.Calls);
        Assert.Equal(sent, worker.Submissions);
    }

    public static async Task VerifySignedAsync(TestApi api, Session owner, SigningWorker worker, Guid tenant,
        Guid company, Guid document, string path, string protocol, string xml, Func<Task<string>> run)
    {
        var sent = worker.Submissions;
        var queries = worker.Lookups;
        (await api.Get(path, owner)).Expect(404);
        var jobs = await Task.WhenAll(api.Post(path, new { }, owner), api.Post(path, new { }, owner));
        Assert.Equal(new[] { 200, 202 }, jobs.Select(j => j.Status).Order());
        const string scope = " where tenant_id = $1 and company_uuid = $2 and document_id = $3";
        Assert.Equal("before", await api.Scalar<string>("select sync_generation from nfce_signature" + scope,
            tenant, company, document));
        Assert.Equal("before", await api.Scalar<string>("select sync_generation from nfce_dispatch" + scope,
            tenant, company, document));
        Assert.Equal("authorized", await run());
        Assert.Equal("idle", await run());
        var receipt = (await api.Get(path + "/receipt", owner)).Expect(200);
        Assert.Equal(protocol, receipt.S("protocol"));
        Assert.Equal(xml, receipt.S("signedXml"));
        Assert.Equal(sent, worker.Submissions);
        Assert.Equal(queries + 1, worker.Lookups);
    }
}
