using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.AiModels;

public sealed class AiModelAuditMigrationTests
{
	private const string Previous = "20261203120000_AiModelRegistry";
	private const string Current = "20261203123000_AiModelRegistryAuditOutbox";

	[Fact]
	public async Task SqliteUpgradeAndRollbackPreserveRegistryConfigurationAsync()
	{
		var token = TestContext.Current.CancellationToken;
		await using var db = new BpmnDbContext(new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite("Data Source=:memory:").Options);
		await db.Database.OpenConnectionAsync(token);
		Assert.False(db.Database.HasPendingModelChanges());
		var migrator = db.GetService<IMigrator>();
		await migrator.MigrateAsync(Previous, token);
		db.AiTenantSettings.Add(new AiTenantSettings { TenantId = "vorhanden", LocalOnly = true });
		await db.SaveChangesAsync(token);
		await migrator.MigrateAsync(Current, token);
		Assert.False(await db.AiModelAuditRecords.AnyAsync(token));
		await migrator.MigrateAsync(Previous, token);
		Assert.True(await db.AiTenantSettings.AnyAsync(s => s.TenantId == "vorhanden" && s.LocalOnly, token));
		Assert.DoesNotContain(Current, await db.Database.GetAppliedMigrationsAsync(token), StringComparer.Ordinal);
	}

	[Theory]
	[InlineData("postgres", "uuid", "bigint")]
	[InlineData("sqlserver", "uniqueidentifier", "bigint")]
	public void ProviderUpgradeAndRollbackUseNativeAuditTypes(string provider, string identifier, string ticks)
	{
		var options = new DbContextOptionsBuilder<BpmnDbContext>();
		if (provider == "postgres")
		{
			options.UseVertexNpgsql("Host=localhost;Database=script_only");
		}
		else
		{
			options.UseVertexSqlServer("Server=localhost;Database=script_only;Integrated Security=true");
		}
		using var db = new BpmnDbContext(options.Options);
		var migrator = db.GetService<IMigrator>();
		var sql = migrator.GenerateScript(Previous, Current);
		Assert.Contains("AiModelAuditRecords", sql, StringComparison.Ordinal);
		Assert.Contains(identifier, sql, StringComparison.OrdinalIgnoreCase);
		Assert.Contains(ticks, sql, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("DROP TABLE", migrator.GenerateScript(Current, Previous), StringComparison.OrdinalIgnoreCase);
	}
}
