using System.Data;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Tests.Infrastructure;

namespace VertexBPMN.Tests.Acceptance;

[Trait("Category", "SqlServerRecoveryAcceptance")]
public sealed class SqlServerRecoveryAcceptanceTests(ITestOutputHelper output)
{
    [Fact]
    public async Task NativeBackupRestoresWaitingTaskAndTimerAndResumesProcess()
    {
        var admin = Environment.GetEnvironmentVariable("VERTEXBPMN_TEST_SQLSERVER_ADMIN");
        var directory = Environment.GetEnvironmentVariable("VERTEXBPMN_TEST_SQLSERVER_BACKUP_DIR");
        Assert.SkipUnless(!string.IsNullOrWhiteSpace(admin) && !string.IsNullOrWhiteSpace(directory),
            "Provide an isolated SQL Server and a scratch directory accessible by both the runner and SQL Server.");
        directory = GetBackupDirectory(directory);
        var ct = TestContext.Current.CancellationToken;
        var server = new SqlConnectionStringBuilder(admin) { InitialCatalog = "master", Pooling = false };
        Assert.Empty(server.AttachDBFilename);
        var source = $"VertexBackup_{Guid.NewGuid():N}";
        var restored = $"VertexRestore_{Guid.NewGuid():N}";
        var file = Path.Combine(directory, source + ".bak");
        await using var src = Context(server, source);
        await using var dst = Context(server, restored);
        try
        {
            var workloadStarted = Stopwatch.GetTimestamp();
            var (instance, task, timer) = await SeedAsync(src, ct);
            await using var master = new SqlConnection(server.ConnectionString);
            await master.OpenAsync(ct);
            await using var command = master.CreateCommand();
            command.CommandTimeout = 240;
            command.Parameters.Add("@source", SqlDbType.NVarChar, 128).Value = source;
            command.Parameters.Add("@restored", SqlDbType.NVarChar, 128).Value = restored;
            command.Parameters.Add("@file", SqlDbType.NVarChar, 4000).Value = file;
            command.Parameters.Add("@data", SqlDbType.NVarChar, 4000).Value = Path.Combine(directory, restored + ".mdf");
            command.Parameters.Add("@log", SqlDbType.NVarChar, 4000).Value = Path.Combine(directory, restored + "_log.ldf");
            command.CommandText = "BACKUP DATABASE @source TO DISK = @file WITH COPY_ONLY, CHECKSUM";
            await command.ExecuteNonQueryAsync(ct);
            var started = Stopwatch.GetTimestamp();
            var checkpointAge = Stopwatch.GetElapsedTime(workloadStarted, started);
            command.CommandText = """
                DECLARE @logicalData sysname = (SELECT name FROM sys.master_files WHERE database_id = DB_ID(@source) AND type = 0);
                DECLARE @logicalLog sysname = (SELECT name FROM sys.master_files WHERE database_id = DB_ID(@source) AND type = 1);
                RESTORE DATABASE @restored FROM DISK = @file WITH CHECKSUM, RECOVERY, MOVE @logicalData TO @data, MOVE @logicalLog TO @log;
                """;
            await command.ExecuteNonQueryAsync(ct);
            await VerifyRestoredWorkloadAsync(dst, instance, task, timer, ct);
            var recoveryTime = Stopwatch.GetElapsedTime(started);
            output.WriteLine($"Backup {new FileInfo(file).Length} bytes. Oldest fixture write at most {checkpointAge} before simulated outage. Restore through task completion {recoveryTime}.");
            Assert.True(checkpointAge <= TimeSpan.FromMinutes(15));
            Assert.True(recoveryTime <= TimeSpan.FromHours(4));
        }
        finally
        {
            using var cleanup = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            try
            {
                await dst.Database.EnsureDeletedAsync(cleanup.Token);
            }
            finally
            {
                await src.Database.EnsureDeletedAsync(cleanup.Token);
                File.Delete(file);
            }
        }
    }

    private static string GetBackupDirectory(string directory)
    {
        Assert.True(Path.IsPathFullyQualified(directory) && Directory.Exists(directory));
        return Path.GetFullPath(directory);
    }

    private static BpmnDbContext Context(SqlConnectionStringBuilder admin, string database)
    {
        var connection = new SqlConnectionStringBuilder(admin.ConnectionString) { InitialCatalog = database };
        return new BpmnDbContext(new DbContextOptionsBuilder<BpmnDbContext>().UseVertexSqlServer(connection.ConnectionString).Options);
    }

    private static CustomWebApplicationFactory Host(BpmnDbContext db) => new CustomWebApplicationFactory().WithTestServices(services =>
    {
        services.RemoveAll<DbContextOptions<BpmnDbContext>>();
        services.AddSingleton(new DbContextOptionsBuilder<BpmnDbContext>().UseVertexSqlServer(db.Database.GetConnectionString()!).Options);
    });

    private static async Task<(Guid Instance, Guid Task, Guid Timer)> SeedAsync(BpmnDbContext db, CancellationToken ct)
    {
        await db.Database.MigrateAsync(ct);
        await using var host = Host(db);
        using var client = host.CreateClient();
        var (instance, task) = await Phase5RecoveryAcceptanceTests.DeployAndStartUserTaskAsync(client, "sql_recovery_task", "Review");
        await Phase5RecoveryAcceptanceTests.DeployAndStartTimerAsync(client, "sql_recovery_timer");
        var timer = await db.Jobs.Where(j => j.Type == "timer" && j.ActivityId == "tm").Select(j => j.Id).SingleAsync(ct);
        return (instance, task, timer);
    }

    private static async Task VerifyRestoredWorkloadAsync(BpmnDbContext db, Guid instance, Guid task, Guid timer, CancellationToken ct)
    {
        Assert.Empty(await db.Database.GetPendingMigrationsAsync(ct));
        Assert.True(await db.Tasks.AnyAsync(t => t.Id == task && t.ProcessInstanceId == instance, ct));
        Assert.True(await db.Jobs.AnyAsync(j => j.Id == timer && j.Type == "timer", ct));
        await using var host = Host(db);
        using var client = host.CreateClient();
        using var response = await client.PostAsJsonAsync($"/api/task/{task}/complete", new { }, ct);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("Completed", await db.ProcessInstances.Where(i => i.Id == instance).Select(i => i.State).SingleAsync(ct));
    }
}
