// Mirrors api/db/migrations/20261208213000_contact_messages.sql

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class ContactMessageConfiguration : IEntityTypeConfiguration<ContactMessage>
{
    public void Configure(EntityTypeBuilder<ContactMessage> builder)
    {
        builder.ToTable("contact_message", t =>
        {
            t.HasCheckConstraint("ck_contact_message_locale", "locale in ('pt-br', 'en', 'es')");
            t.HasCheckConstraint("ck_contact_message_status", "status in ('open', 'replied', 'closed')");
        });
        builder.HasKey(e => e.Id).HasName("pk_contact_message");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Number).UseIdentityAlwaysColumn();
        builder.Property(e => e.Name).HasMaxLength(255);
        builder.Property(e => e.Email).HasMaxLength(255);
        builder.Property(e => e.Phone).HasMaxLength(40);
        builder.Property(e => e.Subject).HasMaxLength(200);
        builder.Property(e => e.Message).HasColumnType("text");
        builder.Property(e => e.Locale).HasMaxLength(10).HasDefaultValue("pt-br");
        builder.Property(e => e.Status).HasMaxLength(20).HasDefaultValue("open");
        builder.Property(e => e.Ip).HasMaxLength(45);
        builder.HasIndex(e => e.CreatedAt).HasDatabaseName("ix_contact_message_created_at");
        builder.HasIndex(e => new { e.Status, e.LastActivityAt }).HasDatabaseName("ix_contact_message_status");
        builder.HasIndex(e => e.Number).IsUnique().HasDatabaseName("uq_contact_message_number");
        builder.HasOne<PlatformAccount>().WithMany().HasForeignKey(e => e.ClosedBy).OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_contact_message_closed_by");
    }
}

public sealed class ContactReplyConfiguration : IEntityTypeConfiguration<ContactReply>
{
    public void Configure(EntityTypeBuilder<ContactReply> builder)
    {
        builder.ToTable("contact_reply");
        builder.HasKey(e => e.Id).HasName("pk_contact_reply");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.AuthorName).HasMaxLength(255);
        builder.Property(e => e.Body).HasColumnType("text");
        builder.HasIndex(e => e.AccountId).HasDatabaseName("ix_contact_reply_account_id");
        builder.HasIndex(e => new { e.ContactId, e.CreatedAt }).HasDatabaseName("ix_contact_reply_contact_id");
        builder.HasOne<ContactMessage>().WithMany().HasForeignKey(e => e.ContactId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_contact_reply_contact_id");
        builder.HasOne<PlatformAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_contact_reply_account_id");
    }
}
