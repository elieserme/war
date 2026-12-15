namespace Decisao.Api.Domain.Entities;

// The contact form of the website: global tables of the platform (no tenant_id)

public sealed class ContactMessage
{
    public Guid Id { get; set; }
    public long Number { get; set; }
    public string Name { get; set; } = "";
    public string Email { get; set; } = "";
    public string? Phone { get; set; }
    public string Subject { get; set; } = "";
    public string Message { get; set; } = "";
    public string Locale { get; set; } = "pt-br";
    public string Status { get; set; } = "open";
    public string? Ip { get; set; }
    public DateTime LastActivityAt { get; set; }
    public DateTime? RepliedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public Guid? ClosedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public sealed class ContactReply
{
    public Guid Id { get; set; }
    public Guid ContactId { get; set; }
    public Guid? AccountId { get; set; }
    public string AuthorName { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
