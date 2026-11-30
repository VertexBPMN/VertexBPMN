using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Infrastructure.Persistence.Services;

namespace VertexBPMN.Tests.Acceptance;

[Trait("Category", "SqlServerMigrationAcceptance")]
public sealed class SqlServerMigrationAcceptanceTests
{
    [Theory]
    [InlineData(nameof(TenantDbContext))]
    [InlineData(nameof(SimulationScenarioDbContext))]
    [InlineData(nameof(ProcessMiningEventDbContext))]
    [InlineData(nameof(DecisionDbContext))]
    public async Task MigrationsApplyToEmptySqlServerDatabaseAndRemainCurrent(string contextName)
    {
        var admin = Environment.GetEnvironmentVariable("VERTEXBPMN_TEST_SQLSERVER_ADMIN");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(admin), "An isolated SQL Server test instance must be configured.");
        var connection = new SqlConnectionStringBuilder(admin) { InitialCatalog = $"VertexMigration_{Guid.NewGuid():N}", Pooling = false };
        Assert.Empty(connection.AttachDBFilename);
        await using DbContext db = contextName switch
        {
            nameof(TenantDbContext) => new TenantDbContext(Options<TenantDbContext>(connection)),
            nameof(SimulationScenarioDbContext) => new SimulationScenarioDbContext(Options<SimulationScenarioDbContext>(connection)),
            nameof(ProcessMiningEventDbContext) => new ProcessMiningEventDbContext(Options<ProcessMiningEventDbContext>(connection)),
            nameof(DecisionDbContext) => new DecisionDbContext(Options<DecisionDbContext>(connection)),
            _ => throw new ArgumentOutOfRangeException(nameof(contextName))
        };
        var ct = TestContext.Current.CancellationToken;
        try
        {
            await db.Database.MigrateAsync(ct);
            Assert.NotEmpty(await db.Database.GetAppliedMigrationsAsync(ct));
            Assert.Empty(await db.Database.GetPendingMigrationsAsync(ct));
            await db.Database.MigrateAsync(ct);
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await db.Database.EnsureDeletedAsync(cleanup.Token);
        }
    }

    private static DbContextOptions<TContext> Options<TContext>(SqlConnectionStringBuilder connection) where TContext : DbContext
        => new DbContextOptionsBuilder<TContext>().UseVertexSqlServer(connection.ConnectionString).Options;
}
