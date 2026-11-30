using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using OpenTelemetry.Trace;
using VertexBPMN.Application;
using VertexBPMN.Application.Messaging;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Engine.Execution;
using VertexBPMN.Engine.Parsing;
using VertexBPMN.Infrastructure.Persistence.InMemory;

namespace VertexBPMN.Tests.Conformance;

public sealed class DistributedConformanceTests
{
	private static string ReferenceDirectory => Path.Combine(AppContext.BaseDirectory, "TestData", "Reference");

	public static IEnumerable<object[]> ReferenceModels() =>
		Directory.EnumerateFiles(ReferenceDirectory, "*.bpmn")
			.Select(path => Path.GetFileName(path))
			.Where(name => !name.Equals("C.7.0.bpmn", StringComparison.OrdinalIgnoreCase))
			.Order(StringComparer.OrdinalIgnoreCase)
			.Select(name => new object[] { name });

	[Theory]
	[MemberData(nameof(ReferenceModels))]
	public async Task DistributedEngine_ExecutesReferenceModel(string bpmnFile)
	{
		using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
		timeoutCts.CancelAfter(TimeSpan.FromSeconds(30));
		var cancellationToken = timeoutCts.Token;
		var xml = await File.ReadAllTextAsync(Path.Combine(ReferenceDirectory, bpmnFile), cancellationToken);
		var parser = new BpmnParser();
		var model = await parser.ParseAsync(xml, cancellationToken);
		using var engine = CreateEngine(parser);

		// MIWG C.9.0 calls ManualCheck (C.9.2), which calls requestDocument_en (C.9.1).
		if (bpmnFile == "C.9.0.bpmn")
		{
			await DeployReferenceModelAsync("C.9.2.bpmn", parser, engine, cancellationToken);
		}
		if (bpmnFile is "C.9.0.bpmn" or "C.9.2.bpmn")
		{
			await DeployReferenceModelAsync("C.9.1.bpmn", parser, engine, cancellationToken);
		}

		var trace = await engine.ExecuteAsync(model, cancellationToken);

		Assert.NotEmpty(trace);
		Assert.Contains(trace, entry => entry.StartsWith("DistributedExecution: Starting process", StringComparison.Ordinal));
	}

	[Fact]
	public async Task DistributedEngine_RejectsMissingDirectAndTransitiveCallTargets()
	{
		var cancellationToken = TestContext.Current.CancellationToken;
		var parser = new BpmnParser();
		using var engine = CreateEngine(parser);
		var xml = await File.ReadAllTextAsync(Path.Combine(ReferenceDirectory, "C.9.0.bpmn"), cancellationToken);
		var model = await parser.ParseAsync(xml, cancellationToken);

		var missingDirect = await Assert.ThrowsAsync<KeyNotFoundException>(() => engine.ExecuteAsync(model, cancellationToken));
		Assert.Contains("'ManualCheck'", missingDirect.Message, StringComparison.Ordinal);

		await DeployReferenceModelAsync("C.9.2.bpmn", parser, engine, cancellationToken);
		var missingTransitive = await Assert.ThrowsAsync<KeyNotFoundException>(() => engine.ExecuteAsync(model, cancellationToken));
		Assert.Contains("'requestDocument_en'", missingTransitive.Message, StringComparison.Ordinal);
	}

	private static async Task DeployReferenceModelAsync(string fileName, BpmnParser parser, DistributedProcessEngine engine, CancellationToken cancellationToken)
	{
		var xml = await File.ReadAllTextAsync(Path.Combine(ReferenceDirectory, fileName), cancellationToken);
		var model = await parser.ParseAsync(xml, cancellationToken);
		await engine.RegisterBpmnModelAsync(model.ProcessId, xml, cancellationToken);
	}

	private static DistributedProcessEngine CreateEngine(BpmnParser parser) =>
		new(NullLogger<DistributedProcessEngine>.Instance,
			new ServiceTaskRegistry(),
			Mock.Of<IMessageDispatcher>(),
			new InMemoryProcessInstanceStore(),
			Mock.Of<IDmnEngine>(),
			Mock.Of<IDmnParser>(),
			Mock.Of<ICmmnParser>(),
			parser,
			Mock.Of<IAiDecisionService>(),
			TracerProvider.Default);
}
