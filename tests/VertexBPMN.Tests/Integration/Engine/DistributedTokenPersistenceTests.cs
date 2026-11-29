using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Infrastructure.Stores;

namespace VertexBPMN.Tests.Integration.Engine;

public sealed class DistributedTokenPersistenceTests
{
	[Fact]
	public async Task UpdatedTokenCanBeReadByItsInstanceAcrossContexts()
	{
		var ct = TestContext.Current.CancellationToken;
		await using var connection = new SqliteConnection("Data Source=:memory:");
		await connection.OpenAsync(ct);
		var options = new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite(connection).Options;
		var instanceId = Guid.NewGuid();
		var otherId = Guid.NewGuid();
		var tokenId = Guid.NewGuid();

		await using (var db = new BpmnDbContext(options))
		{
			await db.Database.EnsureCreatedAsync(ct);
			var store = new ProductionProcessInstanceStore(db);
			var definition = new ProcessDefinition
			{
				Id = Guid.NewGuid(), Key = "orders", Name = "Orders", Version = 1, CreatedAt = DateTime.UtcNow,
				Deployment = new EngineDeployment { Id = Guid.NewGuid(), Name = "Orders", CreatedAt = DateTime.UtcNow }
			};
			db.ProcessDefinitions.Add(definition);
			await db.SaveChangesAsync(ct);
			foreach (var id in new[] { otherId, instanceId })
			{
				await store.SaveInstanceAsync(new ProcessInstance
				{
					Id = id,
					ProcessDefinitionId = definition.Id,
					ProcessId = definition.Key,
					StartedAt = DateTime.UtcNow,
					State = "Running"
				});
			}
			await store.SaveTokenAsync(new ExecutionToken(Guid.NewGuid(), otherId, "other-start", "startEvent"));
			await store.SaveTokenAsync(new ExecutionToken(tokenId, instanceId, "start", "startEvent"));
		}

		await using (var db = new BpmnDbContext(options))
		{
			var next = new ExecutionToken(tokenId, instanceId, "review", "userTask");
			next.SetState(ExecutionToken.WaitingState);
			next.Variables["assignee"] = "auditor";
			await new ProductionProcessInstanceStore(db).SaveTokenAsync(next);
		}

		await using var read = new BpmnDbContext(options);
		var persisted = new ProductionProcessInstanceStore(read);
		var token = Assert.Single(await persisted.GetTokensForInstanceAsync(instanceId, ct));
		Assert.Equal(tokenId, token.Id);
		Assert.Equal("review", token.CurrentNodeId);
		Assert.Equal("userTask", token.NodeType);
		Assert.Equal(ExecutionToken.WaitingState, token.State);
		Assert.Equal("auditor", token.Variables["assignee"].ToString());
		var other = Assert.Single(await persisted.GetTokensForInstanceAsync(otherId, ct));
		Assert.Equal("other-start", other.CurrentNodeId);
		Assert.Equal(ExecutionToken.PendingState, other.State);
	}
}
