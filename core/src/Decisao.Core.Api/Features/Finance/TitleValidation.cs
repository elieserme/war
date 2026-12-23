using System.Globalization;
using System.Text.Json.Nodes;
using Decisao.Core.Api.Features.Purchases;
using Decisao.Core.Api.Features.Registers;
using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.Finance;

public static partial class FinanceEndpoints
{
    private sealed partial class TitleHooks : IResourceHooks
    {
        public async Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            if (existing is not null)
            {
                if (existing.GetString("sourceType") != "manual")
                    throw ProblemException.Conflict("source_document", $"O título {existing.GetString("code")} é de um documento ({existing.GetString("sourceType")}): mude o documento.");
                if (existing.GetString("status") != "open")
                    throw GenericCrudEngine.InvalidDocumentStatus(existing.GetString("status") ?? string.Empty, "alterar");
                if (existing.GetDecimal("paidAmount") > 0m)
                    throw ProblemException.Conflict("title_has_settlements", "O título tem baixas: estorne-as antes de alterar.");
            }
            else if (record.Get("number") is null)
            {
                var (num, code) = await tx.NextDocumentNumberAsync("financial_title", ct);
                record.Set("number", num);
                record.Set("code", code);
                record.Set("status", "open");
                record.Set("sourceType", "manual");
                record.Set("sourceId", null);
                record.Set("cancelledAt", null);
                record.Set("cancelReason", null);

                if (record.RawBody is not null && record.RawBody.TryGetPropertyValue("repeat", out var repNode) && repNode is not null)
                {
                    if (repNode is not JsonObject repObj)
                        throw ProblemException.Invalid("repeat", "Informe a frequência e a quantidade.");
                    var freq = (repObj["frequency"] as JsonValue)?.TryGetValue<string>(out var fs) == true ? fs : string.Empty;
                    if (freq is not ("weekly" or "monthly" or "yearly"))
                        throw ProblemException.Invalid("repeat.frequency", "Use weekly, monthly ou yearly.");
                    if (repObj["count"] is not JsonValue cv || !cv.TryGetValue<decimal>(out var cDec) || cDec != decimal.Truncate(cDec) || cDec < 2m || cDec > 60m)
                        throw ProblemException.Invalid("repeat.count", "Informe de 2 a 60 títulos.");
                    record.Id ??= Guid.CreateVersion7();
                    var recObj = new JsonObject
                    {
                        ["frequency"] = freq,
                        ["count"] = (int)cDec,
                        ["number"] = 1,
                        ["firstTitleId"] = record.Id.Value.ToString()
                    };
                    record.Set("recurrence", recObj.ToJsonString());
                }
            }

            var issueDate = record.Get("issueDate") as DateOnly? ?? TodayLocal();
            record.Set("issueDate", issueDate);
            if (record.Get("competenceDate") is null)
                record.Set("competenceDate", issueDate);

            var kind = record.GetString("kind") ?? "payable";
            var categoryId = record.GetGuid("categoryId")!.Value;
            await RequireCategoryKindAsync(tx, categoryId, kind == "receivable" ? "income" : "expense", "categoryId", ct);

            var partnerId = record.GetGuid("partnerId");
            if (partnerId.HasValue && !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, PartnersEndpoints.PartnerSpec, partnerId.Value, ct))
                throw ProblemException.Invalid("partnerId", "Parceiro não encontrado.");
            var ccId = record.GetGuid("costCenterId");
            if (ccId.HasValue && !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.CostCenterSpec, ccId.Value, ct))
                throw ProblemException.Invalid("costCenterId", "Centro de custo não encontrado.");
            var storeId = record.GetGuid("storeId");
            if (storeId.HasValue && !await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.StoreSpec, storeId.Value, ct))
                throw ProblemException.Invalid("storeId", "Loja não encontrada.");

            var totalAmount = FinanceLedgerService.Scale2(record.GetDecimal("totalAmount"));
            record.Set("totalAmount", totalAmount);
            record.Set("paidAmount", 0m);
            record.Set("creditedAmount", 0m);

            DateOnly firstDue = issueDate;
            if (record.RawBody is not null && record.RawBody.TryGetPropertyValue("firstDueDate", out var fdNode) && fdNode is not null)
            {
                if (fdNode is not JsonValue fdv || !fdv.TryGetValue<string>(out var fdStr) ||
                    !DateOnly.TryParseExact(fdStr.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out firstDue))
                {
                    throw ProblemException.BadRequest("JSON inválido: o valor de 'firstDueDate' deve ser uma data (aaaa-mm-dd).");
                }
            }

            Guid? termId = null;
            if (record.RawBody is not null && record.RawBody.TryGetPropertyValue("paymentTermId", out var ptNode) && ptNode is not null)
            {
                if (ptNode is not JsonValue ptv || !ptv.TryGetValue<string>(out var ptStr) || !Guid.TryParse(ptStr, out var ptGuid))
                    throw ProblemException.BadRequest("JSON inválido: o valor de 'paymentTermId' deve ser um UUID.");
                termId = ptGuid;
            }

            var instSpec = TitleSpec.Children[0];
            if (termId.HasValue)
            {
                if (!await GenericCrudEngine.ExistsAsync(tx.Connection, tx.Transaction, tx.TenantId, RegistersEndpoints.PaymentTermSpec, termId.Value, ct))
                    throw ProblemException.Invalid("paymentTermId", "Condição de pagamento não encontrada.");

                var dues = await FinanceLedgerService.BuildInstallmentsFromTermAsync(tx, termId.Value, firstDue, totalAmount, ct);
                record.Children[0].Clear();
                foreach (var d in dues)
                {
                    var row = new ChildRow(instSpec.Fields.Count);
                    row.Set(instSpec, "dueDate", d.DueDate);
                    row.Set(instSpec, "amount", d.Amount);
                    row.Set(instSpec, "paidAmount", 0m);
                    row.Set(instSpec, "creditedAmount", 0m);
                    row.Set(instSpec, "interestAmount", 0m);
                    row.Set(instSpec, "fineAmount", 0m);
                    row.Set(instSpec, "discountAmount", 0m);
                    row.Set(instSpec, "feeAmount", 0m);
                    row.Set(instSpec, "status", "open");
                    record.Children[0].Add(row);
                }
            }
            else if (record.Children[0].Count == 0)
            {
                var row = new ChildRow(instSpec.Fields.Count);
                row.Set(instSpec, "dueDate", firstDue);
                row.Set(instSpec, "amount", totalAmount);
                row.Set(instSpec, "paidAmount", 0m);
                row.Set(instSpec, "creditedAmount", 0m);
                row.Set(instSpec, "interestAmount", 0m);
                row.Set(instSpec, "fineAmount", 0m);
                row.Set(instSpec, "discountAmount", 0m);
                row.Set(instSpec, "feeAmount", 0m);
                row.Set(instSpec, "status", "open");
                record.Children[0].Add(row);
            }
            else
            {
                var sum = record.Children[0].Sum(r => (decimal)r.Get(instSpec, "amount")!);
                if (FinanceLedgerService.Scale2(sum) != totalAmount)
                    throw ProblemException.Invalid("installments", $"A soma das parcelas ({Plain(sum)}) deve ser igual ao total.");

                var sorted = record.Children[0].OrderBy(r => (DateOnly)r.Get(instSpec, "dueDate")!).ToList();
                record.Children[0].Clear();
                record.Children[0].AddRange(sorted);
            }

            var count = (short)record.Children[0].Count;
            for (short i = 0; i < count; i++)
            {
                var row = record.Children[0][i];
                row.Set(instSpec, "installmentNumber", (short)(i + 1));
                row.Set(instSpec, "installmentsCount", count);
                if (row.Get(instSpec, "status") is null) row.Set(instSpec, "status", "open");
                if (row.Get(instSpec, "paidAmount") is null) row.Set(instSpec, "paidAmount", 0m);
                if (row.Get(instSpec, "creditedAmount") is null) row.Set(instSpec, "creditedAmount", 0m);
                if (row.Get(instSpec, "interestAmount") is null) row.Set(instSpec, "interestAmount", 0m);
                if (row.Get(instSpec, "fineAmount") is null) row.Set(instSpec, "fineAmount", 0m);
                if (row.Get(instSpec, "discountAmount") is null) row.Set(instSpec, "discountAmount", 0m);
                if (row.Get(instSpec, "feeAmount") is null) row.Set(instSpec, "feeAmount", 0m);
            }
        }

        public async Task AfterCreateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            var recJson = record.GetString("recurrence");
            if (string.IsNullOrWhiteSpace(recJson)) return;
            var recObj = JsonNode.Parse(recJson) as JsonObject;
            if (recObj is null) return;
            var number = recObj["number"]?.GetValue<int>() ?? 0;
            if (number != 1) return;

            var freq = recObj["frequency"]?.GetValue<string>() ?? "monthly";
            var count = recObj["count"]?.GetValue<int>() ?? 1;
            var firstId = recObj["firstTitleId"]?.GetValue<string>() ?? record.Id!.Value.ToString();
            var instSpec = TitleSpec.Children[0];
            var baseIssue = (DateOnly)record.Get("issueDate")!;
            var baseComp = (DateOnly)record.Get("competenceDate")!;

            for (var n = 1; n < count; n++)
            {
                var (docNum, docCode) = await tx.NextDocumentNumberAsync("financial_title", ct);
                var next = record.Clone();
                next.Id = Guid.CreateVersion7();
                next.Set("number", docNum);
                next.Set("code", docCode);
                next.Set("issueDate", ShiftDate(baseIssue, freq, n));
                next.Set("competenceDate", ShiftDate(baseComp, freq, n));
                next.Set("recurrence", new JsonObject
                {
                    ["frequency"] = freq,
                    ["count"] = count,
                    ["number"] = n + 1,
                    ["firstTitleId"] = firstId
                }.ToJsonString());

                foreach (var row in next.Children[0])
                {
                    row.Id = null;
                    var due = (DateOnly)row.Get(instSpec, "dueDate")!;
                    row.Set(instSpec, "dueDate", ShiftDate(due, freq, n));
                }

                await GenericCrudEngine.InsertRecordAsync(tx, next, ct);
            }
        }

        public Task BeforeDeleteAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CancellationToken ct)
        {
            if (record.GetString("sourceType") != "manual")
                throw ProblemException.Conflict("source_document", $"O título {record.GetString("code")} é de um documento ({record.GetString("sourceType")}): mude o documento.");
            var status = record.GetString("status") ?? string.Empty;
            if (status != "open")
                throw GenericCrudEngine.InvalidDocumentStatus(status, "excluir");
            if (record.GetDecimal("paidAmount") > 0m)
                throw ProblemException.Conflict("title_has_settlements", "O título tem baixas: estorne-as antes de excluir.");
            return Task.CompletedTask;
        }
    }
}
