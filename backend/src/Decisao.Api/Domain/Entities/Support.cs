namespace Decisao.Api.Domain.Entities;

// The support tickets (04 §15): global tables, like the invoices (no tenant_id); every query of
// the company filters by company_id.

public sealed class SupportTicket
{
    public Guid Id { get; set; }
    public long Number { get; set; }
    public string CompanyId { get; set; } = "";
    public Guid? UserId { get; set; }
    public string Subject { get; set; } = "";
    public string Category { get; set; } = "";
    public string Status { get; set; } = "";
    public string OpenedBy { get; set; } = "";
    public Guid? AccountId { get; set; }
    public DateTime LastMessageAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public Guid? ClosedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public sealed class SupportMessage
{
    public Guid Id { get; set; }
    public Guid TicketId { get; set; }
    public string Author { get; set; } = "";
    public Guid? UserId { get; set; }
    public Guid? AccountId { get; set; }
    public string AuthorName { get; set; } = "";
    public string Body { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

public sealed class SupportAttachment
{
    public Guid Id { get; set; }
    public Guid MessageId { get; set; }
    public string FileName { get; set; } = "";
    public string ContentType { get; set; } = "";
    public int SizeBytes { get; set; }
    public string StorageKey { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}
