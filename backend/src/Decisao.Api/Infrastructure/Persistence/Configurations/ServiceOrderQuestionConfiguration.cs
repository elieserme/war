// Mirrors api/db/migrations/20261202120000_service_order_questions.sql

using Decisao.Api.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace Decisao.Api.Infrastructure.Persistence.Configurations;

public sealed class ServiceOrderQuestionConfiguration : IEntityTypeConfiguration<ServiceOrderQuestion>
{
    public void Configure(EntityTypeBuilder<ServiceOrderQuestion> builder)
    {
        builder.ToTable("service_order_question", t =>
        {
            t.HasCheckConstraint("ck_service_order_question_answer_type", "answer_type in ('text', 'yes_no', 'choice')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Question).HasMaxLength(500);
        builder.Property(e => e.AnswerType).HasMaxLength(10).HasDefaultValue("text");
        builder.Property(e => e.Options).HasColumnType("text[]").HasDefaultValueSql("'{}'");
        builder.Property(e => e.Required).HasDefaultValue(false);
        builder.Property(e => e.Position).HasDefaultValue((short)0);
        builder.Property(e => e.Active).HasDefaultValue(true);
        builder.HasIndex(e => new { e.TenantId, e.Position }).HasDatabaseName("ix_service_order_question_position");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_question_tenant_id");
    }
}

public sealed class ServiceOrderAnswerConfiguration : IEntityTypeConfiguration<ServiceOrderAnswer>
{
    public void Configure(EntityTypeBuilder<ServiceOrderAnswer> builder)
    {
        builder.ToTable("service_order_answer", t =>
        {
            t.HasCheckConstraint("ck_service_order_answer_answer_type", "answer_type in ('text', 'yes_no', 'choice')");
        });
        builder.HasKey(e => new { e.TenantId, e.Id });
        builder.Property(e => e.TenantId).HasMaxLength(14);
        builder.Property(e => e.Id).ValueGeneratedNever();
        builder.Property(e => e.Question).HasMaxLength(500);
        builder.Property(e => e.AnswerType).HasMaxLength(10);
        builder.Property(e => e.Answer).HasMaxLength(2000);
        builder.HasIndex(e => new { e.TenantId, e.QuestionId }).HasDatabaseName("ix_service_order_answer_question_id");
        builder.HasIndex(e => new { e.TenantId, e.ServiceOrderId }).HasDatabaseName("ix_service_order_answer_service_order_id");
        builder.HasOne<Company>().WithMany().HasForeignKey(e => e.TenantId).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_answer_tenant_id");
        builder.HasOne<ServiceOrder>().WithMany(p => p.Answers).HasForeignKey(e => new { e.TenantId, e.ServiceOrderId }).OnDelete(DeleteBehavior.Cascade).HasConstraintName("fk_service_order_answer_service_order_id");
        // A question with answers is not deleted (409): it is deactivated
        builder.HasOne<ServiceOrderQuestion>().WithMany().HasForeignKey(e => new { e.TenantId, e.QuestionId }).OnDelete(DeleteBehavior.NoAction).HasConstraintName("fk_service_order_answer_question_id");
    }
}
