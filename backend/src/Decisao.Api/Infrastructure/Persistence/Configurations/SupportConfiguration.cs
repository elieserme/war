// Mirrors api/db/migrations/20261119193305_support_tickets.sql

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class SupportTicketConfiguration : IEntityTypeConfiguration<SupportTicket>
{
    public void Configure(EntityTypeBuilder<SupportTicket> builder)
    {
        builder.ToTable("support_ticket", t =>
        {
            t.HasCheckConstraint("ck_support_ticket_category", "category in ('question', 'problem', 'billing', 'suggestion')");
            t.HasCheckConstraint("ck_support_ticket_opened_by", "opened_by in ('user', 'operator')");
            t.HasCheckConstraint("ck_support_ticket_status", "status in ('waiting_support', 'waiting_user', 'closed')");
        });
        builder.HasKey(e => e.Id).HasName("pk_support_ticket");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Number).UseIdentityAlwaysColumn();
        builder.Property(e => e.CompanyId).HasMaxLength(14);
        builder.Property(e => e.Subject).HasMaxLength(200);
        builder.Property(e => e.Category).HasMaxLength(20);
        builder.Property(e => e.Status).HasMaxLength(20);
        builder.Property(e => e.OpenedBy).HasMaxLength(10);
        builder.HasIndex(e => new { e.CompanyId, e.LastMessageAt }).HasDatabaseName("ix_support_ticket_company_id");
        builder.HasIndex(e => new { e.Status, e.LastMessageAt }).HasDatabaseName("ix_support_ticket_status");
        builder.HasIndex(e => e.UserId).HasDatabaseName("ix_support_ticket_user_id");
        builder.HasIndex(e => e.Number).IsUnique().HasDatabaseName("uq_support_ticket_number");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.CompanyId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_support_ticket_company_id");
        builder.HasOne<CustomUser>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_support_ticket_user_id");
        builder.HasOne<PlatformAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_support_ticket_account_id");
        builder.HasOne<PlatformAccount>().WithMany().HasForeignKey(e => e.ClosedBy).OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_support_ticket_closed_by");
    }
}

public sealed class SupportMessageConfiguration : IEntityTypeConfiguration<SupportMessage>
{
    public void Configure(EntityTypeBuilder<SupportMessage> builder)
    {
        builder.ToTable("support_message", t => t.HasCheckConstraint("ck_support_message_author", "author in ('user', 'operator')"));
        builder.HasKey(e => e.Id).HasName("pk_support_message");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Author).HasMaxLength(10);
        builder.Property(e => e.AuthorName).HasMaxLength(255);
        builder.Property(e => e.Body).HasColumnType("text");
        builder.HasIndex(e => e.AccountId).HasDatabaseName("ix_support_message_account_id");
        builder.HasIndex(e => new { e.TicketId, e.CreatedAt }).HasDatabaseName("ix_support_message_ticket_id");
        builder.HasIndex(e => e.UserId).HasDatabaseName("ix_support_message_user_id");
        builder.HasOne<SupportTicket>().WithMany().HasForeignKey(e => e.TicketId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_support_message_ticket_id");
        builder.HasOne<CustomUser>().WithMany().HasForeignKey(e => e.UserId).OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_support_message_user_id");
        builder.HasOne<PlatformAccount>().WithMany().HasForeignKey(e => e.AccountId).OnDelete(DeleteBehavior.SetNull).HasConstraintName("fk_support_message_account_id");
    }
}

public sealed class SupportAttachmentConfiguration : IEntityTypeConfiguration<SupportAttachment>
{
    public void Configure(EntityTypeBuilder<SupportAttachment> builder)
    {
        builder.ToTable("support_attachment");
        builder.HasKey(e => e.Id).HasName("pk_support_attachment");
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.FileName).HasMaxLength(255);
        builder.Property(e => e.ContentType).HasMaxLength(100);
        builder.Property(e => e.StorageKey).HasMaxLength(500);
        builder.HasIndex(e => e.MessageId).HasDatabaseName("ix_support_attachment_message_id");
        builder.HasOne<SupportMessage>().WithMany().HasForeignKey(e => e.MessageId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_support_attachment_message_id");
    }
}
