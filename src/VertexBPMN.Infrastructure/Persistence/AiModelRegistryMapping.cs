using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;

namespace VertexBPMN.Infrastructure.Persistence;

internal static class AiModelRegistryMapping
{
	internal static void Configure(ModelBuilder builder, string? tenantCollation)
	{
		var connection = builder.Entity<AiModelConnection>();
		connection.HasKey(row => new { row.TenantId, row.Id });
		connection.Property(row => row.TenantId).HasMaxLength(64).UseCollation(tenantCollation);
		connection.Property(row => row.Name).HasMaxLength(128);
		connection.Property(row => row.Kind).HasMaxLength(32);
		connection.Property(row => row.Protocol).HasMaxLength(32);
		connection.Property(row => row.BaseUrl).HasMaxLength(2048);
		connection.Property(row => row.Model).HasMaxLength(256);
		connection.Property(row => row.CredentialId).HasMaxLength(128);
		connection.Property(row => row.ReasoningEffort).HasMaxLength(32);
		connection.Property(row => row.LastTestStatus).HasMaxLength(64);
		connection.Property(row => row.Version).IsConcurrencyToken();
		connection.HasIndex(row => new { row.TenantId, row.Name }).IsUnique();

		var binding = builder.Entity<AiFeatureBinding>();
		binding.HasKey(row => new { row.TenantId, row.FeatureKey });
		binding.Property(row => row.TenantId).HasMaxLength(64).UseCollation(tenantCollation);
		binding.Property(row => row.FeatureKey).HasMaxLength(64);
		binding.Property(row => row.ConsentedBy).HasMaxLength(512);
		binding.Property(row => row.Version).IsConcurrencyToken();
		binding.HasOne<AiModelConnection>().WithMany()
			.HasForeignKey(row => new { row.TenantId, row.ConnectionId })
			.OnDelete(DeleteBehavior.Restrict);

		var settings = builder.Entity<AiTenantSettings>();
		settings.HasKey(row => row.TenantId);
		settings.Property(row => row.TenantId).HasMaxLength(64).UseCollation(tenantCollation);
		settings.Property(row => row.Version).IsConcurrencyToken();

		var audit = builder.Entity<AiModelAuditRecord>();
		audit.HasKey(row => row.Id);
		audit.Property(row => row.TenantId).HasMaxLength(64).UseCollation(tenantCollation);
		audit.Property(row => row.UserId).HasMaxLength(512);
		audit.Property(row => row.Action).HasMaxLength(64);
		audit.Property(row => row.ResourceId).HasMaxLength(64);
		audit.HasIndex(row => row.TimestampUtcTicks);
	}
}
