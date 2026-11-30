using Moq;
using VertexBPMN.Application;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Domain.Interfaces.Repositories;

namespace VertexBPMN.Tests.Unit.Application;

public sealed class RuntimeServiceTenantTests
{
	[Fact]
	public async Task StartRejectsADefinitionReturnedForACaseDifferentTenant()
	{
		var ct = TestContext.Current.CancellationToken;
		var definitions = new Mock<IProcessDefinitionRepository>(MockBehavior.Strict);
		definitions.Setup(repository => repository.GetLatestByKeyAsync("invoice", "north", ct))
			.ReturnsAsync(new ProcessDefinition { Key = "invoice", TenantId = "North" });
		var execution = new Mock<IProcessExecutionRuntime>(MockBehavior.Strict);
		var service = new RuntimeService(Mock.Of<IProcessInstanceRepository>(), definitions.Object,
			Mock.Of<IProcessMiningEventSink>(), execution.Object);

		await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartProcessByKeyAsync(
			"invoice", tenantId: "north", cancellationToken: ct).AsTask());

		execution.VerifyNoOtherCalls();
	}
}
