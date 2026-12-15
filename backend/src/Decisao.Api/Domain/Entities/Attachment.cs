// Mirrors api/db/migrations/20261120193920_service_order_attachments.sql

using Decisao.Api.Domain.Common;

namespace Decisao.Api.Domain.Entities;

/// <summary>A file of a record of a company (entity_type says of what: the service orders)</summary>
public sealed class Attachment : AuditedEntity
{
    public string EntityType { get; set; } = "";
    public Guid EntityId { get; set; }
    public string Kind { get; set; } = "document";
    public string Path { get; set; } = "";
    public string? ThumbPath { get; set; }
    public string FileName { get; set; } = "";
    public string MimeType { get; set; } = "";
    public int SizeBytes { get; set; }
    public string ChecksumSha256 { get; set; } = "";
    public string? Description { get; set; }
}
