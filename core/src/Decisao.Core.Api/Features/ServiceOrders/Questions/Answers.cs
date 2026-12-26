using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    private sealed partial class ServiceOrderHooks
    {
        private sealed record QuestionRow(Guid Id, string Text, string Kind, string[] Options, bool Required, bool Active);

        private static async Task CheckAnswersAsync(DbWriteTx tx, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            var ansSpec = OrderSpec.Children[2];
            if (existing is not null && !record.ProvidedFields.Contains("answers"))
            {
                record.Children[2].Clear();
                foreach (var r in existing.Children[2])
                {
                    var copy = new ChildRow(r.Values.Length) { Id = r.Id };
                    Array.Copy(r.Values, copy.Values, r.Values.Length);
                    record.Children[2].Add(copy);
                }
            }

            var had = new Dictionary<Guid, ChildRow>();
            if (existing is not null)
            {
                foreach (var r in existing.Children[2])
                {
                    if (r.Get(ansSpec, "questionId") is Guid qid)
                        had[qid] = r;
                }
            }

            var all = new List<QuestionRow>();
            {
                var qCmd = tx.Sql("""
                    select id, question, answer_type, options, required, active
                    from active_service_order_question
                    where (tenant_id, company_uuid) = (select tenant_id, company_uuid from public.company where id = $1 and deleted_at is null)
                    order by position, id
                    """);
                await using var r = await qCmd.ExecuteReaderAsync([tx.TenantId], cancellationToken: ct);
                while (await r.ReadAsync(ct))
                {
                    all.Add(new QuestionRow(
                        r.GetGuid(0),
                        r.GetString(1),
                        r.GetString(2),
                        r.IsDBNull(3) ? [] : r.GetFieldValue<string[]>(3),
                        r.GetBoolean(4),
                        r.GetBoolean(5)));
                }
            }

            var byId = all.ToDictionary(q => q.Id);
            var posById = new Dictionary<Guid, int>(all.Count);
            for (var i = 0; i < all.Count; i++) posById[all[i].Id] = i;

            var kept = new List<ChildRow>();
            var seen = new HashSet<Guid>();
            for (var i = 0; i < record.Children[2].Count; i++)
            {
                var row = record.Children[2][i];
                var qid = row.Get(ansSpec, "questionId") as Guid?;
                if (qid is null)
                    throw ProblemException.Invalid($"answers[{i}].questionId", "não deve ser nulo");

                var found = byId.TryGetValue(qid.Value, out var q);
                var answeredBefore = had.TryGetValue(qid.Value, out var stored);
                if (!found || (!q!.Active && !answeredBefore))
                    throw ProblemException.Invalid($"answers[{i}].questionId", "Pergunta não encontrada ou inativa.");
                if (!seen.Add(qid.Value))
                    throw ProblemException.Invalid($"answers[{i}].questionId", "A pergunta foi respondida duas vezes.");

                var given = ((row.Get(ansSpec, "answer") as string) ?? string.Empty).Trim();
                if (given.Length == 0)
                    continue;

                if (answeredBefore && given == ((stored!.Get(ansSpec, "answer") as string) ?? string.Empty))
                {
                    row.Set(ansSpec, "answer", stored.Get(ansSpec, "answer"));
                    row.Set(ansSpec, "question", stored.Get(ansSpec, "question"));
                    row.Set(ansSpec, "answerType", stored.Get(ansSpec, "answerType"));
                    kept.Add(row);
                    continue;
                }

                if (!TryNormalizeAnswer(q, given, out var normalized))
                {
                    var msg = q.Kind == "choice"
                        ? "Escolha uma das opções: " + string.Join(", ", q.Options) + "."
                        : "Responda Sim ou Não.";
                    throw ProblemException.Invalid($"answers[{i}].answer", msg);
                }

                row.Set(ansSpec, "answer", normalized);
                row.Set(ansSpec, "question", q.Text);
                row.Set(ansSpec, "answerType", q.Kind);
                kept.Add(row);
            }

            kept = kept.OrderBy(r => posById[(Guid)r.Get(ansSpec, "questionId")!]).ToList();
            for (var i = 0; i < kept.Count; i++)
                kept[i].Set(ansSpec, "line", (short)(i + 1));

            record.Children[2].Clear();
            record.Children[2].AddRange(kept);

            if (existing is null && record.GetInstant("offlineAt") is null)
            {
                var answeredSet = kept.Select(r => (Guid)r.Get(ansSpec, "questionId")!).ToHashSet();
                foreach (var q in all)
                {
                    if (q.Active && q.Required && !answeredSet.Contains(q.Id))
                        throw ProblemException.Invalid("answers", $"Responda a pergunta obrigatória \"{q.Text}\".");
                }
            }
        }

        private static bool TryNormalizeAnswer(QuestionRow q, string given, out string normalized)
        {
            if (q.Kind == "yes_no")
            {
                switch (given.ToLowerInvariant())
                {
                    case "sim":
                    case "s":
                    case "yes":
                    case "y":
                    case "true":
                        normalized = "Sim";
                        return true;
                    case "não":
                    case "nao":
                    case "n":
                    case "no":
                    case "false":
                        normalized = "Não";
                        return true;
                    default:
                        normalized = string.Empty;
                        return false;
                }
            }

            if (q.Kind == "choice")
            {
                foreach (var opt in q.Options)
                {
                    if (opt.Equals(given, StringComparison.OrdinalIgnoreCase))
                    {
                        normalized = opt;
                        return true;
                    }
                }
                normalized = string.Empty;
                return false;
            }

            normalized = given;
            return true;
        }
    }
}
