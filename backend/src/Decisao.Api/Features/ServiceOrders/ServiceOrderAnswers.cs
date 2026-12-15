using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Problems;
using Decisao.Api.Domain.Entities;
using Decisao.Api.Features.ServiceOrderQuestions;
using Decisao.Api.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Decisao.Api.Features.ServiceOrders;

/// <summary>An answer of the questionnaire of the opening: a yes_no is answered Sim or Não; a choice, one of the options</summary>
public sealed class AnswerRequest : IChildRequest
{
    public Guid? Id { get; init; }
    public Guid? QuestionId { get; init; }
    public string? Answer { get; init; }
}

public sealed record AnswerResponse(Guid Id, short Line, Guid QuestionId, string Question, string AnswerType, string Answer);

public static class ServiceOrderAnswers
{
    /// <summary>The answer as kept: the yes or no in its words (true, sim, yes...), the option as registered</summary>
    private static string? Normalize(ServiceOrderQuestion q, string given) => q.AnswerType switch
    {
        "yes_no" => given.ToLowerInvariant() switch
        {
            "sim" or "s" or "yes" or "y" or "true" => ServiceOrderQuestionResource.Yes,
            "não" or "nao" or "n" or "no" or "false" => ServiceOrderQuestionResource.No,
            _ => null,
        },
        "choice" => q.Options.FirstOrDefault(o => string.Equals(o, given, StringComparison.OrdinalIgnoreCase)),
        _ => given,
    };

    /// <summary>
    /// Takes the answers of the order: each one of a question of the company (an active one,
    /// unless the order already had it), once, answered as its type asks, with the text and the
    /// type of the question kept; a blank answer is dropped. An answer the order already had, the
    /// same, stays as it was answered (the question may have changed since). An order opened with
    /// connection answers every required question; one opened offline (offlineAt, 13 §4.3) may
    /// lack them, as the device may not have had them.
    /// </summary>
    public static async Task Check(AppDbContext db, ServiceOrder record, bool existing)
    {
        // The answers the order had, by question (as stored: the record already has the new ones)
        var had = existing
            ? (await db.ServiceOrderAnswers.AsNoTracking().Where(a => a.ServiceOrderId == record.Id).ToListAsync())
                .GroupBy(a => a.QuestionId).ToDictionary(g => g.Key, g => g.First())
            : [];
        var all = await db.ServiceOrderQuestions.AsNoTracking().OrderBy(q => q.Position).ThenBy(q => q.Id).ToListAsync();
        var byId = all.ToDictionary(q => q.Id);
        var position = all.Select((q, i) => (q.Id, i)).ToDictionary(p => p.Id, p => p.i);
        var kept = new List<ServiceOrderAnswer>();
        var seen = new HashSet<Guid>();
        for (var i = 0; i < record.Answers.Count; i++)
        {
            var field = $"answers[{i}]";
            var row = record.Answers[i];
            if (row.QuestionId == Guid.Empty)
            {
                throw Problem.Invalid(field + ".questionId", "não deve ser nulo").ToException();
            }
            var answered = had.TryGetValue(row.QuestionId, out var stored);
            if (!byId.TryGetValue(row.QuestionId, out var q) || (!q.Active && !answered))
            {
                throw Problem.Invalid(field + ".questionId", "Pergunta não encontrada ou inativa.").ToException();
            }
            if (!seen.Add(row.QuestionId))
            {
                throw Problem.Invalid(field + ".questionId", "A pergunta foi respondida duas vezes.").ToException();
            }
            var given = row.Answer.Trim();
            if (given.Length == 0)
            {
                continue;
            }
            if (answered && given == stored!.Answer)
            {
                (row.Answer, row.Question, row.AnswerType) = (stored.Answer, stored.Question, stored.AnswerType);
                kept.Add(row);
                continue;
            }
            row.Answer = Normalize(q, given) ?? throw Problem.Invalid(field + ".answer", q.AnswerType == "choice"
                ? "Escolha uma das opções: " + string.Join(", ", q.Options) + "."
                : "Responda Sim ou Não.").ToException();
            row.Question = q.Question;
            row.AnswerType = q.AnswerType;
            kept.Add(row);
        }
        // In the order of the questionnaire
        kept = kept.OrderBy(a => position[a.QuestionId]).ToList();
        for (var i = 0; i < kept.Count; i++)
        {
            kept[i].Line = (short)(i + 1);
        }
        record.Answers.Clear();
        record.Answers.AddRange(kept);
        if (!existing && record.OfflineAt is null)
        {
            var missing = all.FirstOrDefault(q => q.Active && q.Required && kept.All(a => a.QuestionId != q.Id));
            if (missing is not null)
            {
                throw Problem.Invalid("answers", $"Responda a pergunta obrigatória \"{missing.Question}\".").ToException();
            }
        }
    }
}
