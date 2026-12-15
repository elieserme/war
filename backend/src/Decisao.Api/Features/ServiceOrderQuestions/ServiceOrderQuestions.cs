using Decisao.Api.Common.Crud;
using Decisao.Api.Common.Http;
using Decisao.Api.Common.Problems;
using Decisao.Api.Common.Validation;
using Decisao.Api.Domain.Entities;
using FastEndpoints;
using FluentValidation;

namespace Decisao.Api.Features.ServiceOrderQuestions;

// The questionnaire of the opening (04 §11.4): each company registers the questions an order
// answers when it is opened (who may: service_order_questions.*, the owner and the admin by
// default). A question is a free text, a yes or no, or a choice among its options; required
// ones must be answered when the order is opened with connection. The answers are a child of
// the order that keeps the text and the type of the question as they were, so a question
// changed or deactivated later leaves the orders as they were answered. A question with
// answers is not deleted (the FK answers 409): it is deactivated.

[BodyName("entity")]
public sealed class ServiceOrderQuestionRequest : IHasId
{
    public Guid? Id { get; init; }
    public string? Question { get; init; }

    /// <summary>text, yes_no (answered Sim or Não) or choice (one of the options)</summary>
    public string? AnswerType { get; init; } = "text";

    /// <summary>The options of a choice (2 to 20, each up to 100 characters; the blank ones dropped); empty for the others</summary>
    public List<string>? Options { get; init; }

    /// <summary>Must be answered when the order is opened</summary>
    public bool Required { get; init; }

    /// <summary>The order of the questionnaire (then the id)</summary>
    public short? Position { get; init; } = 0;

    /// <summary>An inactive question is no longer asked</summary>
    public bool Active { get; init; } = true;
}

public sealed record ServiceOrderQuestionResponse(Guid Id, string Question, string AnswerType, IReadOnlyList<string> Options,
    bool Required, short Position, bool Active);

public sealed class ServiceOrderQuestionValidator : Validator<ServiceOrderQuestionRequest>
{
    public ServiceOrderQuestionValidator()
    {
        RuleFor(r => r.Question).NotBlank().MaxLength(500);
        RuleFor(r => r.AnswerType).Required().Pattern("text|yes_no|choice");
        RuleForEach(r => r.Options).Must(o => o is null || o.Length <= ServiceOrderQuestionResource.MaxOptionLength)
            .WithMessage("tamanho deve ser entre 0 e 100");
        RuleFor(r => r.Position).Required().AtLeast((short)0).AtMost((short)9999);
    }
}

public sealed class ServiceOrderQuestionResource
    : CrudResource<ServiceOrderQuestion, ServiceOrderQuestionRequest, ServiceOrderQuestionResponse>
{
    public const int MaxOptions = 20;
    public const int MaxOptionLength = 100;

    /// <summary>The answers of a yes_no question</summary>
    public const string Yes = "Sim";

    public const string No = "Não";

    public override string Route => "/v1/service-order-questions";
    public override string Entity => "ServiceOrderQuestion";
    public override string Permission => "service_order_questions";
    public override IReadOnlyList<string> Search => ["question"];

    protected override IEnumerable<ResourceField<ServiceOrderQuestion>> ListFields =>
    [
        ResourceField<ServiceOrderQuestion>.Of("question", e => e.Question),
        ResourceField<ServiceOrderQuestion>.Of("answerType", e => e.AnswerType),
        ResourceField<ServiceOrderQuestion>.Of("required", e => e.Required),
        ResourceField<ServiceOrderQuestion>.Of("position", e => e.Position),
        ResourceField<ServiceOrderQuestion>.Of("active", e => e.Active),
    ];

    public override ServiceOrderQuestionResponse ToResponse(ServiceOrderQuestion e) =>
        new(e.Id, e.Question, e.AnswerType, e.Options.ToList(), e.Required, e.Position, e.Active);

    public override void Apply(ServiceOrderQuestionRequest r, ServiceOrderQuestion e, CrudContext context)
    {
        e.Question = r.Question!.Trim();
        e.AnswerType = r.AnswerType!;
        e.Required = r.Required;
        e.Position = r.Position!.Value;
        e.Active = r.Active;
        e.Options = Options(e.AnswerType, r.Options);
    }

    /// <summary>The options: trimmed, distinct, 2 to 20 for a choice and none for the other types</summary>
    private static List<string> Options(string kind, List<string>? given)
    {
        var options = new List<string>();
        if (kind != "choice")
        {
            return options;
        }
        foreach (var raw in given ?? [])
        {
            var option = (raw ?? "").Trim();
            if (option.Length == 0)
            {
                continue;
            }
            if (options.Any(o => string.Equals(o, option, StringComparison.OrdinalIgnoreCase)))
            {
                throw Problem.Invalid("options", $"A opção \"{option}\" está repetida.").ToException();
            }
            options.Add(option);
        }
        return options.Count is < 2 or > MaxOptions
            ? throw Problem.Invalid("options", $"Uma pergunta de escolha tem de 2 a {MaxOptions} opções.").ToException()
            : options;
    }
}

public sealed class ListServiceOrderQuestions : ListEndpoint<ServiceOrderQuestionResource, ServiceOrderQuestion, ServiceOrderQuestionRequest, ServiceOrderQuestionResponse>;
public sealed class ExportServiceOrderQuestions : ExportEndpoint<ServiceOrderQuestionResource, ServiceOrderQuestion, ServiceOrderQuestionRequest, ServiceOrderQuestionResponse>;
public sealed class CountServiceOrderQuestions : CountEndpoint<ServiceOrderQuestionResource, ServiceOrderQuestion, ServiceOrderQuestionRequest, ServiceOrderQuestionResponse>;
public sealed class ServiceOrderQuestionTrash : TrashEndpoint<ServiceOrderQuestionResource, ServiceOrderQuestion, ServiceOrderQuestionRequest, ServiceOrderQuestionResponse>;
public sealed class GetServiceOrderQuestion : GetEndpoint<ServiceOrderQuestionResource, ServiceOrderQuestion, ServiceOrderQuestionRequest, ServiceOrderQuestionResponse>;
public sealed class CreateServiceOrderQuestion : CreateEndpoint<ServiceOrderQuestionResource, ServiceOrderQuestion, ServiceOrderQuestionRequest, ServiceOrderQuestionResponse>;
public sealed class PutServiceOrderQuestion : PutEndpoint<ServiceOrderQuestionResource, ServiceOrderQuestion, ServiceOrderQuestionRequest, ServiceOrderQuestionResponse>;
public sealed class DeleteServiceOrderQuestion : DeleteEndpoint<ServiceOrderQuestionResource, ServiceOrderQuestion, ServiceOrderQuestionRequest, ServiceOrderQuestionResponse>;
public sealed class ServiceOrderQuestionRevisions : RevisionsEndpoint<ServiceOrderQuestionResource, ServiceOrderQuestion, ServiceOrderQuestionRequest, ServiceOrderQuestionResponse>;
public sealed class RestoreServiceOrderQuestion : RestoreEndpoint<ServiceOrderQuestionResource, ServiceOrderQuestion, ServiceOrderQuestionRequest, ServiceOrderQuestionResponse>;
