// Generated from the Go API migrations (api/db/migrations); the constraints and indexes of
// the table (a table of the platform: no tenant_id).

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class PaymentEventConfiguration : IEntityTypeConfiguration<PaymentEvent>
{
    public void Configure(EntityTypeBuilder<PaymentEvent> builder)
    {
        builder.ToTable("payment_event");
        builder.HasKey(e => e.Id).HasName("pk_payment_event");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Provider).HasMaxLength(30);
        builder.Property(e => e.ExternalId).HasMaxLength(100);
        builder.Property(e => e.Topic).HasMaxLength(50);
        builder.Property(e => e.ResourceId).HasMaxLength(100);
        builder.Property(e => e.Payload).HasColumnType("jsonb");
        builder.Property(e => e.Error).HasColumnType("text");
        builder.HasIndex(e => new { e.Provider, e.ExternalId }, "uq_payment_event_external_id").IsUnique().HasDatabaseName("uq_payment_event_external_id");
    }
}
