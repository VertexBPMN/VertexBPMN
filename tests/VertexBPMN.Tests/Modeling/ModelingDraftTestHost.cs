using System.Security.Claims;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Domain.Interfaces.Repositories;
using VertexBPMN.Engine;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Infrastructure.Persistence;
using VertexBPMN.Infrastructure.Persistence.Repositories;
using VertexBPMN.Infrastructure.Persistence.Services;

namespace VertexBPMN.Tests.Modeling;

internal sealed class ModelingDraftTestHost : IAsyncDisposable
{
	internal const string ValidXml = """
		<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL" targetNamespace="urn:tests"><process id="invoice" isExecutable="true">
		<startEvent id="s"/><userTask id="review"/><endEvent id="e"/>
		<sequenceFlow id="in" sourceRef="s" targetRef="review"/><sequenceFlow id="out" sourceRef="review" targetRef="e"/></process></definitions>
		""";
	private readonly SqliteConnection _engine = new($"Data Source=modeling-{Guid.NewGuid():N};Mode=Memory;Cache=Shared;Pooling=False");
	private readonly SqliteConnection _audit = new("Data Source=:memory:");
	private readonly ServiceProvider _provider;
	private readonly AsyncServiceScope _request;

	private ModelingDraftTestHost(string response, bool separateApprover, TimeProvider? clock, ILoggerProvider? logs)
	{
		var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>(StringComparer.Ordinal)
		{
			["AiModeling:RequireSeparateApprover"] = separateApprover.ToString()
		}).Build();
		var services = new ServiceCollection();
		services.AddLogging();
		if (logs is not null)
		{
			services.AddSingleton(logs);
		}
		if (clock is not null)
		{
			services.AddSingleton(clock);
		}
		services.AddSingleton<IConfiguration>(config);
		services.AddDbContext<BpmnDbContext>(o => o.UseSqlite(_engine.ConnectionString));
		services.AddDbContext<ProcessMiningEventDbContext>(o => o.UseSqlite(_audit));
		services.AddScoped<IAuditLogService, AuditLogService>();
		services.AddScoped<IProcessDefinitionRepository, ProcessDefinitionRepository>();
		services.AddScoped<IRepositoryService, VertexBPMN.Application.RepositoryService>();
		services.AddEngineServices(config);
		services.AddSingleton<IModelingLlmClient>(new LocalFake(response));
		_provider = services.BuildServiceProvider();
		_request = _provider.CreateAsyncScope();
	}

	internal ProcessModelDraftService Drafts => _request.ServiceProvider.GetRequiredService<ProcessModelDraftService>();
	internal BpmnDbContext Engine => _request.ServiceProvider.GetRequiredService<BpmnDbContext>();
	internal ProcessMiningEventDbContext Audit => _request.ServiceProvider.GetRequiredService<ProcessMiningEventDbContext>();
	internal DraftAuditDelivery Delivery => _request.ServiceProvider.GetRequiredService<DraftAuditDelivery>();
	internal Task CloseEngineStoreAsync() => _engine.CloseAsync();
	internal static ClaimsPrincipal Actor(string role = "ProcessManager", string user = "author", string tenant = "tenant-a") =>
		new(new ClaimsIdentity([new Claim("sub", user), new Claim("tenant_id", tenant), new Claim(ClaimTypes.Role, role)], "fixture"));

	internal static async Task<ModelingDraftTestHost> CreateAsync(string response = ValidXml, bool separateApprover = true,
		TimeProvider? clock = null, ILoggerProvider? logs = null)
	{
		var host = new ModelingDraftTestHost(response, separateApprover, clock, logs);
		var token = TestContext.Current.CancellationToken;
		try
		{
			await host._engine.OpenAsync(token);
			await host._audit.OpenAsync(token);
			await host.Engine.Database.EnsureCreatedAsync(token);
			await host.Audit.Database.EnsureCreatedAsync(token);
			return host;
		}
		catch
		{
			await host.DisposeAsync();
			throw;
		}
	}

	internal async Task EnableAsync() =>
		await Engine.FeatureFlags.Where(f => f.Name == "ai-modeling").ExecuteUpdateAsync(set => set.SetProperty(f => f.Enabled, true), TestContext.Current.CancellationToken);

	public async ValueTask DisposeAsync()
	{
		await _request.DisposeAsync();
		await _provider.DisposeAsync();
		await _audit.DisposeAsync();
		await _engine.DisposeAsync();
	}

	private sealed class LocalFake(string xml) : IModelingLlmClient
	{
		public string ModelVersion => "fixture-model-v1";
		public Task<string> CompleteAsync(string systemInstructions, string userData, CancellationToken cancellationToken)
		{
			cancellationToken.ThrowIfCancellationRequested();
			return Task.FromResult(xml);
		}
	}
}
