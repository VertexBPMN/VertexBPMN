using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using Moq;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Infrastructure.Persistence.Services;

namespace VertexBPMN.Tests.Unit.Infrastructure;

public sealed class PersistentCredentialServiceTests
{
	private static readonly string[] ExpectedCredentialKeys = ["token"];

	[Fact]
	public async Task RotationCanBeReadAfterReopeningDatabaseWithExistingKeyRing()
	{
		var directory = Directory.CreateTempSubdirectory("vertex-credential-");
		try
		{
			var keyRing = directory.CreateSubdirectory("keys");
			var database = new DbContextOptionsBuilder<BpmnDbContext>()
				.UseSqlite($"Data Source={Path.Combine(directory.FullName, "credentials.db")};Pooling=False").Options;
			var cancellation = TestContext.Current.CancellationToken;
			var audit = Mock.Of<IAuditLogService>();
			var logger = Mock.Of<Microsoft.Extensions.Logging.ILogger<PersistentCredentialService>>();
			string id;
			await using (var writer = new BpmnDbContext(database))
			{
				await writer.Database.EnsureCreatedAsync(cancellation);
				var service = new PersistentCredentialService(writer, DataProtectionProvider.Create(keyRing), audit, logger);
				var credential = await service.CreateAsync("tenant-a", new CredentialWriteRequest(
					"Rotation", "api-key", null, new Dictionary<string, string>(StringComparer.Ordinal) { ["token"] = "before" }), cancellation);
				id = credential.Id;
				Assert.True(await service.RotateSecretAsync("tenant-a", id, new("token", "after"), cancellation));
			}
			await using var reader = new BpmnDbContext(database);
			var restarted = new PersistentCredentialService(reader, DataProtectionProvider.Create(keyRing), audit, logger);
			Assert.Null(await restarted.ResolveSecretAsync("tenant-b", id, "token", cancellation));
			Assert.Equal("after", await restarted.ResolveSecretAsync("tenant-a", id, "token", cancellation));
		}
		finally
		{
			directory.Delete(recursive: true);
		}
	}

	[Fact]
	public async Task CreateAndResolve_EncryptsValuesAndReturnsMetadataOnly()
	{
		var options = new DbContextOptionsBuilder<BpmnDbContext>()
			.UseInMemoryDatabase(Guid.NewGuid().ToString())
			.Options;
		await using var db = new BpmnDbContext(options);
		var audit = new Mock<IAuditLogService>();
		var service = CreateService(db, audit);

		var metadata = await service.CreateAsync("tenant-a", new CredentialWriteRequest(
			"Payments", "api-key", "Payment gateway", new Dictionary<string, string>(StringComparer.Ordinal) { ["token"] = "super-secret-value" }), TestContext.Current.CancellationToken);

		Assert.DoesNotContain("super-secret-value", metadata.ToString(), StringComparison.Ordinal);
		Assert.Equal(ExpectedCredentialKeys, metadata.SecretKeys);

		var stored = await db.Credentials.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
		Assert.DoesNotContain("super-secret-value", stored.ProtectedValues, StringComparison.Ordinal);
		Assert.Equal("super-secret-value", await service.ResolveSecretAsync("tenant-a", metadata.Id, "token", TestContext.Current.CancellationToken));
		audit.Verify(value => value.RecordAsync(It.Is<AuditLog>(log => log.Action == "credential.created"), It.IsAny<CancellationToken>()), Times.Once);
	}

	[Fact]
	public async Task ListAndResolve_AreTenantIsolated()
	{
		var options = new DbContextOptionsBuilder<BpmnDbContext>()
			.UseInMemoryDatabase(Guid.NewGuid().ToString())
			.Options;
		await using var db = new BpmnDbContext(options);
		var service = CreateService(db, new Mock<IAuditLogService>());
		var created = await service.CreateAsync("tenant-a", new CredentialWriteRequest(
			"Only A", "password", null, new Dictionary<string, string>(StringComparer.Ordinal) { ["password"] = "a-secret" }), TestContext.Current.CancellationToken);

		Assert.Single(await service.ListAsync("tenant-a", TestContext.Current.CancellationToken));
		Assert.Empty(await service.ListAsync("tenant-b", TestContext.Current.CancellationToken));
		Assert.Null(await service.GetAsync("tenant-b", created.Id, TestContext.Current.CancellationToken));
		Assert.Null(await service.ResolveSecretAsync("tenant-b", created.Id, "password", TestContext.Current.CancellationToken));
		Assert.False(await service.DeleteAsync("tenant-b", created.Id, TestContext.Current.CancellationToken));
		Assert.True(await service.DeleteAsync("tenant-a", created.Id, TestContext.Current.CancellationToken));
	}

	private static PersistentCredentialService CreateService(BpmnDbContext db, Mock<IAuditLogService> audit) =>
		new(db, DataProtectionProvider.Create("VertexBPMN.Tests"), audit.Object,
			Mock.Of<Microsoft.Extensions.Logging.ILogger<PersistentCredentialService>>());
}
