using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

/// <summary>A question of the questionnaire of the opening of the service orders (04 §11.4)</summary>
public sealed class ServiceOrderQuestion : AuditedEntity
{
    public string Question { get; set; } = "";

    /// <summary>text, yes_no or choice</summary>
    public string AnswerType { get; set; } = "text";

    public List<string> Options { get; set; } = [];
    public bool Required { get; set; }
    public short Position { get; set; }
    public bool Active { get; set; } = true;
}

/// <summary>The answer of an order, with the text and the type of the question when it was answered</summary>
public sealed class ServiceOrderAnswer : AuditedEntity
{
    public Guid ServiceOrderId { get; set; }
    public short Line { get; set; }
    public Guid QuestionId { get; set; }
    public string Question { get; set; } = "";
    public string AnswerType { get; set; } = "text";
    public string Answer { get; set; } = "";
}
