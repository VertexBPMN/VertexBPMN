using System.Text;
using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Infrastructure.Messaging;

namespace VertexBPMN.Tests.Acceptance;

[Trait("Category", "Phase3ExternalAcceptance")]
public sealed class KafkaOutboxAcceptanceTests
{
	[Fact]
	public async Task IndependentConsumerReadsStableIdentityOnRedelivery()
	{
		var connection = Environment.GetEnvironmentVariable("VERTEXBPMN_TEST_KAFKA");
		Assert.SkipWhen(string.IsNullOrWhiteSpace(connection), "Set VERTEXBPMN_TEST_KAFKA to the isolated acceptance broker.");
		var topic = $"vertex-qual-{Guid.NewGuid():N}";
		using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		deadline.CancelAfter(TimeSpan.FromSeconds(45));
		var ct = deadline.Token;
		using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = connection }).Build();
		await admin.CreateTopicsAsync([new TopicSpecification { Name = topic, ReplicationFactor = 1, NumPartitions = 1 }],
			new CreateTopicsOptions { RequestTimeout = TimeSpan.FromSeconds(10) }).WaitAsync(ct);
		try
		{
			using var transport = new KafkaRuntimeOutboxTransport(new RuntimeOutboxOptions { ConnectionString = connection, Destination = topic });
			Assert.True((await transport.CheckHealthAsync(ct)).IsHealthy);
			using var consumer = new ConsumerBuilder<string, string>(new ConsumerConfig { BootstrapServers = connection, GroupId = topic,
				EnableAutoCommit = false, AutoOffsetReset = AutoOffsetReset.Earliest }).Build();
			consumer.Assign(new TopicPartitionOffset(topic, 0, Offset.Beginning));
			var message = new RuntimeOutboxMessage { Id = Guid.NewGuid(), ProcessInstanceId = Guid.NewGuid(), TenantId = "test",
				EventType = "Completed", Payload = """{"amount":42}""", OccurredAt = DateTime.UtcNow };
			await transport.PublishAsync(message, ct);
			await transport.PublishAsync(message, ct);
			for (var copy = 0; copy < 2; copy++)
			{
				var record = consumer.Consume(ct);
				Assert.Equal(copy, record.Offset.Value);
				Assert.Equal(message.ProcessInstanceId.ToString("N"), record.Message.Key);
				Assert.Equal(message.Id.ToString("N"), Encoding.UTF8.GetString(record.Message.Headers.GetLastBytes("vertexbpmn-message-id")));
				var body = JsonElement.Parse(record.Message.Value);
				Assert.Equal(message.Id, body.GetProperty("id").GetGuid());
				Assert.Equal(message.TenantId, body.GetProperty("tenantId").GetString());
				Assert.Equal(42, body.GetProperty("payload").GetProperty("amount").GetInt32());
			}
			consumer.Close();
		}
		finally
		{
			await admin.DeleteTopicsAsync([topic], new DeleteTopicsOptions { RequestTimeout = TimeSpan.FromSeconds(10) });
		}
	}
}
