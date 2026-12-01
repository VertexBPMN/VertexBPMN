using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;

namespace VertexBPMN.Infrastructure.Persistence;

internal static class ProcessModelDraftMapping
{
	internal static void Configure(ModelBuilder builder, string? tenantCollation)
	{
		var draft = builder.Entity<ProcessModelDraft>();
		draft.HasKey(d => d.Id);
		draft.Property(d => d.TenantId).HasMaxLength(64).UseCollation(tenantCollation);
		draft.Property(d => d.CreatedBy).HasMaxLength(512);
		draft.Property(d => d.ApprovedBy).HasMaxLength(512);
		draft.Property(d => d.State).HasConversion<string>().HasMaxLength(16);
		draft.Property(d => d.Revision).IsConcurrencyToken();
		draft.Property(d => d.PromptVersion).HasMaxLength(64);
		draft.Property(d => d.ModelVersion).HasMaxLength(256);
		draft.Property(d => d.PromptHash).HasMaxLength(64);
		draft.HasIndex(d => new { d.TenantId, d.State });
		var quota = builder.Entity<ModelingGenerationQuota>();
		quota.HasKey(q => q.TenantId);
		quota.Property(q => q.TenantId).HasMaxLength(64).UseCollation(tenantCollation);
		quota.Property(q => q.Revision).IsConcurrencyToken();
		var audit = builder.Entity<ModelingAuditRecord>();
		audit.HasKey(a => a.Id);
		audit.Property(a => a.TenantId).HasMaxLength(64);
		audit.Property(a => a.UserId).HasMaxLength(512);
		audit.Property(a => a.Action).HasMaxLength(64);
		audit.HasIndex(a => new { a.DraftId, a.Revision }).IsUnique();
		audit.HasIndex(a => a.TimestampUtcTicks);
	}
}
