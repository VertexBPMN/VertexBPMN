using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.AiModels;

public sealed class AiModelMigrationSqlTests
{
	private const string Previous = "20261130190235_ProcessModelDrafts";
	private const string Registry = "20261203120000_AiModelRegistry";

	[Fact]
	public void PostgreSqlScriptUsesNativeTypesAndTenantForeignKey()
	{
		var options = new DbContextOptionsBuilder<BpmnDbContext>()
			.UseVertexNpgsql("Host=localhost;Database=script_only").Options;
		var sql = VerifyMigrationScripts(options);
		Assert.Contains("\"Id\" uuid", sql, StringComparison.Ordinal);
		Assert.Contains("\"Enabled\" boolean", sql, StringComparison.Ordinal);
		Assert.Contains("FOREIGN KEY (\"TenantId\", \"ConnectionId\")", sql, StringComparison.Ordinal);
	}

	[Fact]
	public void SqlServerScriptUsesNativeTypesAndCaseSensitiveTenantKeys()
	{
		var options = new DbContextOptionsBuilder<BpmnDbContext>()
			.UseVertexSqlServer("Server=localhost;Database=script_only;Integrated Security=true").Options;
		var sql = VerifyMigrationScripts(options);
		Assert.Contains("[Id] uniqueidentifier", sql, StringComparison.Ordinal);
		Assert.Contains("[Enabled] bit", sql, StringComparison.Ordinal);
		Assert.Contains("[TenantId] nvarchar(64) COLLATE Latin1_General_100_BIN2", sql, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("FOREIGN KEY ([TenantId], [ConnectionId])", sql, StringComparison.Ordinal);
	}

	private static string VerifyMigrationScripts(DbContextOptions<BpmnDbContext> options)
	{
		using var database = new BpmnDbContext(options);
		var migrator = database.GetService<IMigrator>();
		var upgrade = migrator.GenerateScript(Previous, Registry);
		var rollback = migrator.GenerateScript(Registry, Previous);
		foreach (var table in new[] { "AiModelConnections", "AiFeatureBindings", "AiTenantSettings" })
		{
			Assert.Contains(table, upgrade, StringComparison.Ordinal);
			Assert.Contains(table, rollback, StringComparison.Ordinal);
		}
		Assert.Contains("CREATE UNIQUE INDEX", upgrade, StringComparison.Ordinal);
		Assert.Contains("ai-models", upgrade, StringComparison.Ordinal);
		Assert.Contains("DROP TABLE", rollback, StringComparison.Ordinal);
		Assert.Contains("ai-models", rollback, StringComparison.Ordinal);
		return upgrade;
	}
}
