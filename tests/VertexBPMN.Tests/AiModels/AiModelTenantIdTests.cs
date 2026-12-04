using Microsoft.EntityFrameworkCore;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.AiModels;

public sealed class AiModelTenantIdTests
{
	[Theory]
	[InlineData(" tenant")]
	[InlineData("tenant ")]
	[InlineData("tenant\t")]
	[InlineData("")]
	[InlineData(" ")]
	public void RejectsEmptyOrPaddedTenant(string tenant)
	{
		using var database = CreateDatabase();
		Assert.Throws<ArgumentException>(() => new AiModelQueries(database, tenant));
	}

	[Fact]
	public void RejectsTenantExceedingStorageLimit()
	{
		using var database = CreateDatabase();
		Assert.Throws<ArgumentException>(() => new AiModelQueries(database, new string('a', 65)));
	}

	[Fact]
	public void AcceptsTenantAtStorageLimit()
	{
		using var database = CreateDatabase();
		var queries = new AiModelQueries(database, new string('a', 64));
		Assert.NotNull(queries.Connections);
	}

	private static BpmnDbContext CreateDatabase() =>
		new(new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite("Data Source=:memory:").Options);
}
