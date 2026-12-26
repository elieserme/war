using Decisao.Core.Api.Infrastructure.Data;
using Decisao.Core.Api.Infrastructure.Http;
using Decisao.Core.Api.Infrastructure.Security;

namespace Decisao.Core.Api.Features.ServiceOrders;

public static partial class ServiceOrdersEndpoints
{
    public static readonly ResourceSpec QuestionSpec = new()
    {
        Entity = "ServiceOrderQuestion",
        Table = "service_order_question",
        RowSecurity = true,
        Permission = "service_order_questions",
        Fields =
        [
            new("question", "question", ColumnKind.Text, NotBlank: true, MaxLength: 500),
            new("answerType", "answer_type", ColumnKind.Text, Required: true, ExactFilter: true, Pattern: "text|yes_no|choice", DefaultValue: "text"),
            new("options", "options", ColumnKind.TextList, MaxLength: 100, DefaultValue: Array.Empty<string>(), AllowBlankElements: true),
            new("required", "required", ColumnKind.Bool, DefaultValue: false),
            new("position", "position", ColumnKind.SmallInt, MinValue: 0, MaxValue: 9999, DefaultValue: (short)0),
            new("active", "active", ColumnKind.Bool, DefaultValue: true),
        ],
        SearchJsonFields = ["question"],
        Hooks = new QuestionHooks()
    };

    private sealed class QuestionHooks : IResourceHooks
    {
        public Task ValidateAsync(DbWriteTx tx, CallerContext caller, CrudRecord record, CrudRecord? existing, CancellationToken ct)
        {
            record.Set("question", (record.GetString("question") ?? string.Empty).Trim());
            var type = record.GetString("answerType") ?? "text";
            if (type != "choice")
            {
                record.Set("options", Array.Empty<string>());
                return Task.CompletedTask;
            }

            var raw = record.Get("options") as string[] ?? [];
            var clean = new List<string>();
            foreach (var opt in raw)
            {
                var t = opt.Trim();
                if (t.Length == 0) continue;
                if (clean.Any(x => x.Equals(t, StringComparison.OrdinalIgnoreCase)))
                    throw ProblemException.Invalid("options", $"A opção \"{t}\" está repetida.");
                clean.Add(t);
            }

            if (clean.Count < 2 || clean.Count > 20)
                throw ProblemException.Invalid("options", "Uma pergunta de escolha tem de 2 a 20 opções.");

            record.Set("options", clean.ToArray());
            return Task.CompletedTask;
        }
    }
}
