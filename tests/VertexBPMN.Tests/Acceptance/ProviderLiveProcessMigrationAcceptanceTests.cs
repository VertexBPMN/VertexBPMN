using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Acceptance;

public sealed class ProviderLiveProcessMigrationAcceptanceTests
{
    [Fact]
    [Trait("Category", "Phase3ExternalAcceptance")]
    public async Task PostgresPreservesSnapshotsRollbackAndTargetContinuation()
    {
        var admin = Environment.GetEnvironmentVariable("VERTEXBPMN_TEST_POSTGRES_ADMIN");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(admin), "Requires an isolated PostgreSQL database administrator.");
        var target = new NpgsqlConnectionStringBuilder(admin) { Database = $"vertex_migration_{Guid.NewGuid():N}", Pooling = false };
        await QualifyAsync(new DbContextOptionsBuilder<BpmnDbContext>().UseVertexNpgsql(target.ConnectionString).Options);
    }

    [Fact]
    [Trait("Category", "SqlServerMigrationAcceptance")]
    public async Task SqlServerPreservesSnapshotsRollbackAndTargetContinuation()
    {
        var admin = Environment.GetEnvironmentVariable("VERTEXBPMN_TEST_SQLSERVER_ADMIN");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(admin), "Requires an isolated SQL Server administrator.");
        var target = new SqlConnectionStringBuilder(admin) { InitialCatalog = $"VertexMigration_{Guid.NewGuid():N}", Pooling = false };
        await QualifyAsync(new DbContextOptionsBuilder<BpmnDbContext>().UseVertexSqlServer(target.ConnectionString).Options);
    }

    private static async Task QualifyAsync(DbContextOptions<BpmnDbContext> options)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var db = new BpmnDbContext(options);
        try
        {
            await db.Database.MigrateAsync(ct);
            await using var factory = new CustomWebApplicationFactory().WithLiveProcessMigrationEnabled().WithTestServices(services =>
            {
                services.RemoveAll<DbContextOptions<BpmnDbContext>>();
                services.AddSingleton(options);
            });
            using var client = factory.CreateClient();
            await new LiveProcessMigrationScenario(client).VerifySnapshotRollbackAndContinuationAsync();
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await db.Database.EnsureDeletedAsync(cleanup.Token);
        }
    }
}
