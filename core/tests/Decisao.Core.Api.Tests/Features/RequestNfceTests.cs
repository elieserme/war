using Decisao.Core.Api.Infrastructure.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Http;
using Decisao.Core.Api.Features.Fiscal;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Decisao.Core.Api.Infrastructure.Security;
using Decisao.Core.Api.Tests.Infrastructure;

namespace Decisao.Core.Api.Tests.Features;

[Collection("api")]
public sealed class RequestNfceTests(ApiFixture fixture)
{
    [Fact]
    public async Task CentralRequestsReserveOnceAndKeepTheOriginalSnapshot()
    {
        using var worker = new SigningWorker();
        var key = Convert.FromBase64String(worker.Key);
        await using var api = await fixture.Start(false, services =>
            services.AddHttpClient<FiscalWorkerClient>().ConfigurePrimaryHttpMessageHandler(() => worker),
            "SYNC_GENERATION", "after", "FISCAL_A1_KEY", worker.Key, "FISCAL_A1_ROOTS_FILE", worker.Roots,
            "FISCAL_WORKER_URL", "http://localhost", "FISCAL_WORKER_SECRET", worker.Secret);
        var owner = await api.SignUp("Fiscal", Values.NumericCnpj());
        var store = (await api.Get("/v1/stores", owner)).Expect(200).S("0.id");
        var path = "/v1/fiscal/establishments/" + store;
        var docs = path + "/simulation/documents";
        var issuer = new { cnpj = owner.CompanyId, state = "SP", municipality = "3550308", regime = "mei",
            revision = 0, stateRegistration = "123" };
        (await api.Put(path, issuer, owner)).Expect(200);
        var central = new { model = 65, series = 18, environment = "homologation" };
        var seriesId = (await api.Post(path + "/series", central, owner)).Expect(201).S("id");
        var another = (await api.Post(path + "/series", central with { series = 19 }, owner)).Expect(201).S("id");
        var terminalId = Guid.CreateVersion7();
        (await api.Put("/v1/sync/devices/" + terminalId, new { platform = "windows", pending = 0 }, owner)).Expect(201);
        var exclusive = (await api.Post(path + "/series",
            new { model = 65, series = 17, terminalId, environment = "homologation" }, owner)).Expect(201).S("id");
        var unitId = (await api.Get("/v1/units?code=UN", owner)).Expect(200).S("0.id");
        var productId = await api.Create(owner, "/v1/products", new { sku = "CAF", name = "Cafe", unitId,
            salePrice = "10", ncm = "19059090", origin = 0 });
        var warehouseId = (await api.Get("/v1/warehouses?isDefault=true", owner)).Expect(200).S("0.id");
        (await api.Post("/v1/stock/adjustments", new { warehouseId, reason = "initial",
            items = new[] { new { productId, quantity = "10", unitCost = "4" } } }, owner)).Expect(201);
        var scenario = new { issuer.state, issuer.regime, destination = "SP", operation = "sale", recipient = "consumer",
            classification = "19059090", origin = 0 };
        var components = new[] { ("icms","102"), ("pis","07"), ("cofins","07") }.Select(x =>
            new { tax = x.Item1, code = x.Item2, rate = 0, reduction = 0, includeFreight = false });
        (await api.Post(path + "/tax/rules", new { scenario, components, validFrom = "2025-01-01",
            reference = "Teste", cfop = "5102" }, owner)).Expect(201);
        var cash = (await api.Get("/v1/payment-methods?kind=cash", owner)).Expect(200);
        (await api.Post("/v1/cash-sessions/open", new { storeId = store, financialAccountId = cash.S("0.financialAccountId"),
            openingAmount = "0" }, owner)).Expect(201);
        async Task<Guid> Sale(string channel)
        {
            var id = Guid.CreateVersion7();
            var time = channel == "counter" ? (DateTime?)null : DateTime.UtcNow;
            (await api.Post("/v1/sales-orders", new { id, storeId = store, channel, complete = true,
                offlineAt = time, items = new[] { new { productId, quantity = "1" } },
                payments = new[] { new { paymentMethodId = cash.S("0.id"), amount = "10" } } }, owner)).Expect(201);
            return id;
        }

        var saleId = await Sale("counter");
        var address = new { name = "Rua Teste", number = "1", district = "Centro", city = "Sao Paulo",
            issuer.municipality, zip = "01001000" };
        var layout = new { issuerAddress = address, payments = Array.Empty<object>() };
        var request = new { id = Guid.CreateVersion7(), saleId, seriesId, model = "65", destination = "SP",
            recipient = "consumer", nfe = layout };
        (await api.Post(docs, request, await api.SignUp("Outra"))).Expect(404);
        (await api.Post(docs, request, await api.Member(owner, "seller"))).Expect(403);
        (await api.Post(docs, request with { model = "55" }, owner)).Problem(422, "invalid_document");
        (await api.Post(docs, request with { seriesId = exclusive }, owner)).Problem(422, "invalid_series");
        (await api.Post(docs, request with { destination = "RJ" }, owner)).Problem(422, "invalid_document_context");
        (await api.Post(docs, request with { nfe = layout with { payments = [new { paymentId = Guid.NewGuid() }] } }, owner))
            .Problem(422, "unsupported_nfe_payment");
        var gaps = path + "/series/" + seriesId + "/gaps";
        Assert.Equal("0", (await api.Get(gaps, owner)).Expect(200).S("lastNumber"));

        var tenant = await api.Scalar<Guid>("select public.core_tenant($1)", owner.CompanyId);
        var company = await api.Scalar<Guid>("select public.core_company($1)", owner.CompanyId);
        await using var restored = await fixture.Start("SYNC_GENERATION", "restored");
        foreach (var candidate in new[] { request, request, request with { id = Guid.CreateVersion7(), seriesId = another } })
            (await restored.Post(docs, candidate, owner)).Problem(409, "numbering_review_required");
        const string issuerScope = " where tenant_id = $1 and company_uuid = $2 and id = $3";
        var storeId = Guid.Parse(store);
        await api.Scalar<int>("update fiscal_issuer set sync_generation = null" + issuerScope, tenant, company, storeId);
        (await api.Post(docs, request, owner)).Problem(409, "numbering_review_required");
        Assert.Equal("0", (await api.Get(gaps, owner)).Expect(200).S("lastNumber"));
        await api.Scalar<int>("update fiscal_issuer set sync_generation = 'after'" + issuerScope, tenant, company, storeId);

        // The backup contains the company but no issuer. Recreating the profile and
        // series in this generation cannot establish which numbers are still available.
        const string companyScope = " where tenant_id = $1 and company_uuid = $2";
        Assert.Equal("after", await api.Scalar<string>("select sync_generation from company" + companyScope,
            tenant, company));
        foreach (var legacy in new[] { false, true })
        {
            await api.Scalar<int>("update company set sync_generation = case when $3 then null else 'before' end" +
                companyScope, tenant, company, legacy);
            (await api.Post(docs, request, owner)).Problem(409, "numbering_review_required");
            (await api.Post(docs, request with { id = Guid.CreateVersion7(), seriesId = another }, owner))
                .Problem(409, "numbering_review_required");
            Assert.Equal("0", (await api.Get(gaps, owner)).Expect(200).S("lastNumber"));
        }
        await api.Scalar<int>("update company set sync_generation = 'after'" + companyScope, tenant, company);

        var replies = await Task.WhenAll(api.Post(docs, request, owner), api.Post(docs, request, owner));
        Assert.Single(replies, r => r.Status == 201);
        Assert.Single(replies, r => r.Status == 200);
        Assert.Equal(replies[0].Text, replies[1].Text);
        Assert.Equal(replies[0].Text, (await restored.Post(docs, request, owner)).Text);
        var first = replies[0].Json!;
        Assert.Equal("requested", first.S("status"));
        Assert.Equal("1", first.S("number"));
        Assert.Equal("18", first.S("series"));
        Assert.Equal(saleId.ToString(), first.S("saleId"));
        Assert.Equal(request.id.ToString(), first.S("id"));
        Assert.Null(first["digest"]);
        Assert.Null(first["protocol"]);
        (await api.Get(docs + "/" + request.id + "/xml", owner)).Expect(404);
        (await api.Post(docs, request with { seriesId = another }, owner)).Problem(409, "document_conflict");
        (await api.Post(docs, request with { id = Guid.CreateVersion7() }, owner)).Problem(409, "source_already_linked");

        var mobile = request with { id = Guid.CreateVersion7(), saleId = await Sale("mobile") };
        var desktop = request with { id = Guid.CreateVersion7(), saleId = await Sale("desktop") };
        var batch = await Task.WhenAll(api.Post(docs, mobile, owner), api.Post(docs, desktop, owner));
        Assert.Equal(new[] { "2", "3" }, batch.Select(x => x.Expect(201).S("number")).Order());
        var history = (await api.Get(gaps, owner)).Expect(200);
        Assert.Equal("3", history.S("lastNumber"));
        Assert.Empty(history["items"]!.AsArray());
        Assert.Equal(3, (await api.Get(docs + "?status=requested", owner)).Expect(200).AsArray().Count);
        Assert.Empty((await api.Get(docs + "?status=validated", owner)).Expect(200).AsArray());

        var race = request with { id = Guid.CreateVersion7(), saleId = await Sale("counter") };
        var competing = await Task.WhenAll(api.Post(docs, race, owner),
            api.Post(docs, race with { id = Guid.CreateVersion7(), seriesId = another }, owner));
        Assert.Single(competing, r => r.Status == 201);
        Assert.Single(competing, r => r.Status == 409).Problem(409, "source_already_linked");
        Assert.Equal(4L, await api.Scalar<long>("""
            select sum(last_number) from fiscal_series where tenant_id = public.core_tenant($1)
              and company_uuid = public.core_company($1) and deleted_at is null
            """, owner.CompanyId));

        (await api.Put(path, issuer with { revision = 1, stateRegistration = "456" }, owner)).Expect(200);
        Assert.Equal(first.ToJsonString(), (await api.Post(docs, request, owner)).Expect(200).ToJsonString());
        (await restored.Post(docs, request with { id = Guid.CreateVersion7(), saleId = Guid.CreateVersion7() }, owner))
            .Problem(409, "numbering_review_required");
        const string scope = " from nfce_contingency where tenant_id = $1 and company_uuid = $2 and id = $3";
        var body = await api.Scalar<byte[]>("select body" + scope, tenant, company, request.id);
        var hash = await api.Scalar<string>("select request_hash" + scope, tenant, company, request.id);
        var context = Encoding.UTF8.GetBytes($"nfce/request/v1/{tenant}/{company}/{store}/{request.id}/{hash}");
        using var snapshot = JsonDocument.Parse(new SecretSealer(key).UnsealBytes(body!, context));
        var original = snapshot.RootElement;
        Assert.Equal("123", original.GetProperty("issuer").GetProperty("stateRegistration").GetString());
        Assert.Equal("5102", original.GetProperty("sale").GetProperty("items")[0].GetProperty("cfop").GetString());
        Assert.Equal(10m, original.GetProperty("sale").GetProperty("total").GetDecimal());
        Assert.Equal(1L, await api.Scalar<long>("""
            select count(*) from audit_logs where tenant_id = $1 and company_uuid = $2 and entity_name = 'NfceRequest'
              and entity_id = $3 and not (new_values ? 'body')
            """, tenant, company, request.id.ToString()));
        Assert.Equal(1L, await api.Scalar<long>("""
            select count(*) from audit_record where tenant_id = $1 and company_uuid = $2
              and entity_type = 'NfceRequest' and entity_id = $3
            """, tenant, company, request.id));

        var dispatch = path + "/homologation/dispatches/" + request.id;
        (await api.Get(dispatch, owner)).Expect(404);
        (await api.Post(dispatch, new { }, await api.Member(owner, "seller"))).Expect(403);
        (await api.Post(dispatch, new { }, await api.SignUp("Outra fila"))).Expect(404);
        (await api.Post(dispatch, new { }, owner)).Problem(409, "validated_nfe_required");

        var events = docs + "/" + request.id + "/events";
        var sign = new { id = Guid.CreateVersion7(), action = "sign" };
        (await api.Post(events, sign, await api.Member(owner, "seller"))).Expect(403);
        (await api.Post(events, sign, await api.SignUp("Outra"))).Expect(404);
        (await api.Post(events, sign with { id = Guid.Empty }, owner)).Problem(422, "invalid_event");
        (await api.Post(events, sign with { id = request.id }, owner)).Problem(409, "event_conflict");
        (await api.Post(events, sign with { action = "submit" }, owner)).Problem(409, "invalid_document_transition");
        (await api.Post(events, sign, owner)).Problem(409, "certificate_missing");
        var password = Guid.NewGuid().ToString();
        var cert = worker.Issue(owner.CompanyId, password);
        (await api.Put("https://localhost" + path + "/certificate", StoreCertificateTests.Upload(cert, password), owner)).Expect(200);
        (await api.Post(events, sign, owner)).Problem(409, "certificate_untrusted");
        worker.Publish(cert, password, false, omitRootList: true);
        (await api.Post(events, sign, owner)).Problem(409, "certificate_untrusted");
        worker.Publish(cert, password, false, expired: true);
        (await api.Post(events, sign, owner)).Problem(409, "certificate_untrusted");
        worker.Publish(cert, password, false, revokeIssuer: true);
        (await api.Post(events, sign, owner)).Problem(409, "certificate_untrusted");
        worker.Publish(cert, password, false);
        var signed = await Task.WhenAll(api.Post(events, sign, owner), api.Post(events, sign, owner));
        var result = signed[0].Expect(200);
        Assert.Equal(signed[0].Text, signed[1].Text);
        Assert.Equal(5, worker.Calls);
        Assert.Equal("validated", result.S("status"));
        Assert.Equal("2", result.S("revision"));
        Assert.Equal("1", result.S("number"));
        Assert.Null(result["protocol"]);
        var xml = await api.Get(docs + "/" + request.id + "/xml", owner);
        Assert.Equal(200, xml.Status);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(xml.Bytes)), result.S("digest"));
        Assert.Contains("<IE>123</IE>", xml.Text);
        Assert.Contains("<tpEmis>1</tpEmis>", xml.Text);
        Assert.Contains("<tpAmb>2</tpAmb>", xml.Text);
        Assert.DoesNotContain("<dhCont>", xml.Text);
        Assert.Equal(result.ToJsonString(), (await api.Post(docs, request, owner)).Expect(200).ToJsonString());
        var validated = (await api.Get(docs + "?status=validated", owner)).Expect(200);
        Assert.Equal(result.ToJsonString(), Assert.Single(validated.AsArray())!.ToJsonString());
        (await api.Post(events, sign with { id = Guid.CreateVersion7() }, owner)).Problem(409, "invalid_document_transition");
        (await api.Post(events, new { sign.id, sign.action, reason = "Outro" }, owner)).Problem(409, "event_conflict");
        (await api.Post(docs + "/" + mobile.id + "/events", sign, owner)).Problem(409, "event_conflict");
        (await api.Post(docs, request with { id = sign.id }, owner)).Problem(409, "event_conflict");
        const string signatureScope = " where tenant_id = $1 and company_uuid = $2 and document_id = $3";
        var originalBody = await api.Scalar<byte[]>("select body from nfce_signature" + signatureScope,
            tenant, company, request.id);
        await api.Scalar<int>("update nfce_signature set body = set_byte(body,0,get_byte(body,0) # 1)" + signatureScope,
            tenant, company, request.id);
        (await api.Post(dispatch, new { }, owner)).Problem(409, "invalid_dispatch_archive");
        await api.Scalar<int>("update nfce_signature set body = $4" + signatureScope,
            tenant, company, request.id, originalBody!);
        (await api.Get(dispatch, owner)).Expect(404);
        var jobs = await Task.WhenAll(api.Post(dispatch, new { }, owner), api.Post(dispatch, new { }, owner));
        foreach (var job in jobs) job.Expect(job.Status == 200 ? 200 : 202);
        var queued = Assert.Single(jobs, x => x.Status == 202).Expect(202);
        Assert.Equal(queued.ToJsonString(), Assert.Single(jobs, x => x.Status == 200).Expect(200).ToJsonString());
        Assert.Equal(request.id.ToString(), queued.S("documentId"));
        Assert.Equal("pending", queued.S("status"));
        Assert.Equal("SP65", queued.S("authorizer"));
        Assert.Equal("0", queued.S("attempts"));
        Assert.Null(queued["protocol"]);
        Assert.NotNull(queued["nextAttempt"]);
        Assert.Matches("^35[0-9]{42}$", queued.S("accessKey"));
        Assert.Contains("Id=\"NFe" + queued.S("accessKey") + "\"", xml.Text);
        Assert.Equal(result.S("digest"), await api.Scalar<string>("select digest from nfce_dispatch" + signatureScope,
            tenant, company, request.id));
        var receiptPath = dispatch + "/receipt";
        (await api.Get(receiptPath, owner)).Expect(404);
        var current = await api.Get(dispatch, owner);
        Assert.Equal("no-store", current.Header("Cache-Control"));
        Assert.Equal(queued.ToJsonString(), current.Expect(200).ToJsonString());
        var branch = await api.Create(owner, "/v1/stores", new { code = "F2", name = "Filial" });
        (await api.Get(dispatch.Replace(store, branch), owner)).Expect(404);
        var admin = await api.Member(owner, "admin");
        (await api.Put($"/v1/users/{await api.MemberId(owner, admin.Email)}",
            new { roleIds = new[] { await api.RoleId(owner, "admin") }, storeIds = new[] { branch }, status = "active" }, owner)).Expect(200);
        (await api.Get(dispatch, admin)).Problem(403, "store_forbidden");
        var authContext = new DefaultHttpContext { RequestServices = api.Services };
        authContext.Request.Headers.Authorization = "Bearer " + owner.AccessToken;
        var caller = await AuthHelpers.AuthenticateAsync(authContext);
        var processor = ActivatorUtilities.CreateInstance<SimulateNfceDispatch>(api.Services);
        Task<string> Run() => processor.ProcessNextAsync(caller, Guid.Parse(store), CancellationToken.None);
        var raced = await Task.WhenAll(Run(), Run());
        Assert.Equal(new[] { "idle", "lookup" }, raced.Order());
        Assert.Equal(1, worker.Submissions);
        Assert.NotNull(worker.AcceptedProtocol);
        Assert.Equal(0, worker.Lookups);
        var replay = (await api.Get(dispatch, owner)).Expect(200);
        Assert.Equal(replay.ToJsonString(), (await api.Post(dispatch, new { }, owner)).Expect(200).ToJsonString());
        Assert.Equal("lookup", replay.S("status"));
        Assert.Equal("1", replay.S("attempts"));
        Assert.Equal(queued.S("accessKey"), replay.S("accessKey"));
        Assert.Equal("exchange_failed", replay.S("code"));
        Assert.NotNull(replay["nextAttempt"]);
        Assert.Null(replay["protocol"]);
        (await api.Get(receiptPath, owner)).Expect(404);
        await api.Scalar<int>("update nfce_dispatch set next_attempt = now()" + signatureScope, tenant, company, request.id);
        Assert.Equal("authorized", await Run());
        Assert.Equal("idle", await Run());
        Assert.Equal(1, worker.Submissions);
        Assert.Equal(1, worker.Lookups);
        var recovered = (await api.Get(dispatch, owner)).Expect(200);
        Assert.Equal("2", recovered.S("attempts"));
        Assert.Equal(worker.AcceptedProtocol, recovered.S("protocol"));
        Assert.Equal("100", recovered.S("code"));
        Assert.Null(recovered["nextAttempt"]);
        var recoveredReceipt = (await api.Get(receiptPath, owner)).Expect(200);
        Assert.Equal(xml.Text, recoveredReceipt.S("signedXml"));
        Assert.Equal(worker.AcceptedProtocol, recoveredReceipt.S("protocol"));
        Assert.Equal(recovered.ToJsonString(), (await api.Post(dispatch, new { }, owner)).Expect(200).ToJsonString());
        Assert.Equal(4L, await api.Scalar<long>("""
            select count(*) from audit_logs where tenant_id = $1 and company_uuid = $2 and entity_name = 'NfceDispatch'
              and entity_id = $3 and action = 'update' and new_values->>'simulation' = 'true'
              and not (new_values ?| array['access_key','body','digest','protocol'])
            """, tenant, company, request.id.ToString()));

        await DispatchRecovery.VerifyAsync(api, owner, worker, tenant, company, request.id, dispatch, Run);

        // Simulate worker outcomes locally and check that polling never advances the job.
        foreach (var (state, rechecked, canRecheck) in new[] {
            ("review", false, true), ("review", true, false), ("rejected", false, false) })
        {
            await api.Scalar<int>("update nfce_dispatch set status = $4, code = '217', protocol = null, rechecked = $5" + signatureScope,
                tenant, company, request.id, state, rechecked);
            var answer = (await api.Get(dispatch, owner)).Expect(200);
            Assert.Equal(state, answer.S("status"));
            (await api.Get(receiptPath, owner)).Expect(404);
            Assert.Equal(canRecheck, answer["canRecheck"]!.GetValue<bool>());
            Assert.Null(answer["nextAttempt"]);
            Assert.Equal("217", answer.S("code"));
            Assert.Equal(answer.ToJsonString(), (await api.Get(dispatch, owner)).Expect(200).ToJsonString());
        }
        await api.Scalar<int>("""
            update nfce_dispatch set status = 'authorized', code = '100', service_code = '107',
                protocol = '123456789012345', checked_at = now(), cancel_status = 'lookup'
            """ + signatureScope, tenant, company, request.id);
        var authorized = (await api.Get(dispatch, owner)).Expect(200);
        Assert.Equal("authorized", authorized.S("status"));
        Assert.Equal("123456789012345", authorized.S("protocol"));
        Assert.Equal("107", authorized.S("serviceCode"));
        Assert.NotNull(authorized["checkedAt"]);
        Assert.Equal("lookup", authorized.S("cancelStatus"));
        Assert.Null(authorized["cancelProtocol"]);
        (await api.Get(receiptPath, admin)).Problem(403, "store_forbidden");
        (await api.Get(receiptPath.Replace(store, branch), owner)).Expect(404);
        var receiptReply = await api.Get(receiptPath, owner);
        Assert.Equal("no-store", receiptReply.Header("Cache-Control"));
        var receipt = receiptReply.Expect(200);
        Assert.Equal(request.id.ToString(), receipt.S("id"));
        Assert.Equal(saleId.ToString(), receipt.S("saleId"));
        Assert.Equal(authorized.S("protocol"), receipt.S("protocol"));
        Assert.Equal(result.S("digest"), receipt.S("digest"));
        Assert.Equal(xml.Text, receipt.S("signedXml"));
        Assert.Equal(receiptReply.Text, (await api.Get(receiptPath, owner)).Text);
        await api.Scalar<int>("update nfce_dispatch set protocol = null" + signatureScope, tenant, company, request.id);
        (await api.Get(receiptPath, owner)).Problem(409, "archive_mismatch");
        await api.Scalar<int>("update nfce_dispatch set protocol = '123456789012345', access_key = repeat('0',44)" +
            signatureScope, tenant, company, request.id);
        (await api.Get(receiptPath, owner)).Problem(409, "archive_mismatch");
        await api.Scalar<int>("update nfce_dispatch set access_key = $4, digest = repeat('0',64)" +
            signatureScope, tenant, company, request.id, queued.S("accessKey"));
        (await api.Get(receiptPath, owner)).Problem(409, "archive_mismatch");
        await api.Scalar<int>("update nfce_dispatch set digest = $4" + signatureScope,
            tenant, company, request.id, result.S("digest"));
        Assert.Equal(receiptReply.Text, (await api.Get(receiptPath, owner)).Text);
        await api.Scalar<int>("update nfce_dispatch set cancel_status = 'cancelled', cancel_protocol = '12345678901234567'" +
            signatureScope, tenant, company, request.id);
        var cancelled = (await api.Get(dispatch, owner)).Expect(200);
        Assert.Equal("cancelled", cancelled.S("status"));
        (await api.Get(receiptPath, owner)).Expect(404);
        Assert.Equal("cancelled", cancelled.S("cancelStatus"));
        Assert.Equal("12345678901234567", cancelled.S("cancelProtocol"));
        Assert.Equal("1", cancelled.S("attempts"));
        Assert.Equal(cancelled.ToJsonString(), (await api.Post(dispatch, new { }, owner)).Expect(200).ToJsonString());
        await api.Scalar<int>("update nfce_dispatch set deleted_at = now()" + signatureScope, tenant, company, request.id);
        (await api.Get(dispatch, owner)).Expect(404);
        Assert.Equal(1L, await api.Scalar<long>("""
            select count(*) from audit_logs where tenant_id = $1 and company_uuid = $2 and entity_name = 'NfceDispatch'
              and entity_id = $3 and action = 'create' and not (new_values ?| array['access_key','body','digest'])
            """, tenant, company, request.id.ToString()));
        Assert.Equal(1L, await api.Scalar<long>("""
            select count(*) from audit_record where tenant_id = $1 and company_uuid = $2
              and entity_type = 'NfceDispatch' and entity_id = $3 and rev_type = 0
            """, tenant, company, request.id));
        worker.Publish(cert, password, true);
        (await api.Post(docs + "/" + mobile.id + "/events", sign with { id = Guid.CreateVersion7() }, owner))
            .Problem(409, "certificate_untrusted");
        Assert.Equal(signed[0].Text, (await api.Post(events, sign, owner)).Text);
        Assert.Equal(6, worker.Calls);
        Assert.Equal(1L, await api.Scalar<long>("""
            select count(*) from audit_logs where tenant_id = $1 and company_uuid = $2 and entity_name = 'NfceSignature' and action = 'create'
              and entity_id = $3 and not (new_values ? 'body')
            """, tenant, company, sign.id.ToString()));
        Assert.Equal(1L, await api.Scalar<long>("""
            select count(*) from audit_record where tenant_id = $1 and company_uuid = $2
              and entity_type = 'NfceSignature' and entity_id = $3
            """, tenant, company, sign.id));

        worker.Publish(cert, password, false);
        async Task<string> Queue(Guid id, bool legacy = false)
        {
            (await api.Post(docs + "/" + id + "/events", sign with { id = Guid.CreateVersion7() }, owner)).Expect(200);
            if (legacy)
                await api.Scalar<int>("update nfce_signature set sync_generation=null" + signatureScope, tenant, company, id);
            var url = path + "/homologation/dispatches/" + id;
            (await api.Post(url, new { }, owner)).Expect(202);
            return url;
        }

        // The simulator has no record of a pending document from a prior generation.
        var missing = await Queue(mobile.id, legacy: true);
        Assert.True(await api.Scalar<bool>("select sync_generation is null from nfce_dispatch" + signatureScope,
            tenant, company, mobile.id));
        Assert.Equal("review", await Run());
        var review = (await api.Get(missing, owner)).Expect(200);
        Assert.Equal("217", review.S("code"));
        Assert.Equal("true", review.S("canRecheck"));
        Assert.Equal("idle", await Run());
        Assert.Equal(1, worker.Submissions);

        // Expire a lease while the first response is still in flight. Its error cannot overwrite the newer result.
        var late = await Queue(desktop.id);
        worker.AfterAcceptance = async () =>
        {
            await api.Scalar<int>("update nfce_dispatch set next_attempt = now()" + signatureScope,
                tenant, company, desktop.id);
            Assert.Equal("authorized", await Run());
        };
        Assert.Equal("superseded", await Run());
        var final = (await api.Get(late, owner)).Expect(200);
        Assert.Equal("authorized", final.S("status"));
        Assert.Equal(worker.AcceptedProtocol, final.S("protocol"));
        Assert.Equal(2, worker.Submissions);
        Assert.Equal(6, worker.Lookups);

        var keys = ActivatorUtilities.CreateInstance<FiscalKeyRehearsal>(api.Services);
        Task<int> Check(string current, string? replacement = null) =>
            keys.RunAsync(caller, Guid.Parse(store), current, replacement, CancellationToken.None);
        var next = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        foreach (var invalid in new[] { "", "invalid", next })
            Assert.Equal("fiscal_key_check_failed", (await Assert.ThrowsAsync<ProblemException>(() => Check(invalid))).Code);
        foreach (var invalid in new[] { "", "invalid", worker.Key })
            await Assert.ThrowsAsync<ProblemException>(() => Check(worker.Key, invalid));
        var restricted = new DefaultHttpContext { RequestServices = api.Services };
        restricted.Request.Headers.Authorization = "Bearer " + admin.AccessToken;
        var branchUser = await AuthHelpers.AuthenticateAsync(restricted);
        var denied = await Assert.ThrowsAsync<ProblemException>(() =>
            keys.RunAsync(branchUser, Guid.Parse(store), worker.Key, next, CancellationToken.None));
        Assert.Equal(403, denied.Status);
        var expected = await Check(worker.Key);
        Assert.Equal(8, expected);
        Assert.Equal(body, await api.Scalar<byte[]>("select body" + scope, tenant, company, request.id));
        Assert.Equal(expected, await Check(worker.Key, next));
        Assert.NotEqual(body, await api.Scalar<byte[]>("select body" + scope, tenant, company, request.id));
        await Assert.ThrowsAsync<ProblemException>(() => Check(worker.Key));
        Assert.Equal(expected, await Check(next));
        Assert.Equal((long)expected, await api.Scalar<long>("""
            select count(*) from audit_record where tenant_id = $1 and company_uuid = $2
              and data = '{"keyRotated":true}'::jsonb
            """, tenant, company));
        var previousKey = worker.Key;
        worker.Key = next;
        await using var reopened = await fixture.Start(false, services =>
            services.AddHttpClient<FiscalWorkerClient>().ConfigurePrimaryHttpMessageHandler(() => worker),
            "SYNC_GENERATION", "before", "FISCAL_A1_KEY", next, "FISCAL_A1_ROOTS_FILE", worker.Roots,
            "FISCAL_WORKER_URL", "http://localhost", "FISCAL_WORKER_SECRET", worker.Secret);
        Assert.Equal(xml.Text, (await reopened.Get(docs + "/" + request.id + "/xml", owner)).Text);
        var pending = competing.Single(r => r.Status == 201).Expect(201).S("id");
        var signing = sign with { id = Guid.CreateVersion7() };
        await DispatchRecovery.VerifyReservationAsync(api, owner, worker, tenant, company, Guid.Parse(pending),
            path, signing);
        (await reopened.Post(docs + "/" + pending + "/events", signing, owner)).Expect(200);
        var signedAfterRotation = await reopened.Get(docs + "/" + pending + "/xml", owner);
        Assert.Equal(200, signedAfterRotation.Status);
        Assert.Equal(expected + 1, await Check(next, previousKey));
        Assert.Equal(signedAfterRotation.Text, (await api.Get(docs + "/" + pending + "/xml", owner)).Text);
        Assert.Equal(xml.Text, (await api.Get(docs + "/" + request.id + "/xml", owner)).Text);
        Assert.Equal(final.ToJsonString(), (await api.Get(late, owner)).Expect(200).ToJsonString());

        worker.Key = previousKey;
        worker.AfterAcceptance = null;
        var protocol = worker.AcceptBeforeRestore(tenant, company, Guid.Parse(store), Guid.Parse(pending), signedAfterRotation.Text);
        var calls = worker.Calls;
        (await api.Post(docs + "/" + pending + "/events", signing, owner)).Expect(200);
        Assert.Equal(calls, worker.Calls);
        await DispatchRecovery.VerifySignedAsync(api, owner, worker, tenant, company, Guid.Parse(pending),
            path + "/homologation/dispatches/" + pending, protocol, signedAfterRotation.Text, Run);
    }
}
