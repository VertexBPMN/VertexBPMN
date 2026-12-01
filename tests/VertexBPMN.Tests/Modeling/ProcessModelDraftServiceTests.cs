using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.Modeling;

public sealed class ProcessModelDraftServiceTests
{
	private const string PrivateDescription = "synthetic-sensitive-description-834";
	private static readonly string[] Roles = ["Admin", "ProcessManager", "ReadOnly"];
	private static readonly string[] Actions = ["create", "get", "validate", "submit", "approve", "deploy"];
	private static CancellationToken Token => TestContext.Current.CancellationToken;
	private static ClaimsPrincipal Author => ModelingDraftTestHost.Actor();
	private static ClaimsPrincipal Reviewer => ModelingDraftTestHost.Actor(user: "reviewer");

	public static TheoryData<string, string> RolesAndActions =>
		new(from role in Roles
			from action in Actions
			select (role, action));

	[Theory]
	[MemberData(nameof(RolesAndActions))]
	public async Task EnforcesRoleMatrix(string role, string action)
	{
		await using var host = await ModelingDraftTestHost.CreateAsync();
		await host.EnableAsync();
		var draft = await PrepareAsync(host.Drafts, action);
		var caller = ModelingDraftTestHost.Actor(role, "operator");
		var error = await Record.ExceptionAsync(() => InvokeAsync(host.Drafts, caller, action, draft));
		if (role == "ReadOnly" && action is not ("get" or "validate"))
		{
			Assert.Equal(403, Assert.IsType<ModelingRequestException>(error).StatusCode);
		}
		else
		{
			Assert.Null(error);
		}
	}

	[Theory]
	[InlineData("get")]
	[InlineData("validate")]
	[InlineData("submit")]
	[InlineData("approve")]
	[InlineData("reject")]
	[InlineData("deploy")]
	public async Task OtherTenantCannotActEvenAsAdmin(string action)
	{
		await using var host = await ModelingDraftTestHost.CreateAsync();
		await host.EnableAsync();
		var draft = await PrepareAsync(host.Drafts, action);
		var caller = ModelingDraftTestHost.Actor("Admin", "outsider", "tenant-b");
		var error = await Assert.ThrowsAsync<ModelingRequestException>(() => InvokeAsync(host.Drafts, caller, action, draft));
		Assert.Equal(404, error.StatusCode);
		Assert.False(await host.Engine.EngineDeployments.AnyAsync(Token));
	}

	[Fact]
	public async Task HumanApprovalIsRevisionBoundAndDeploymentIsIdempotent()
	{
		await using var host = await ModelingDraftTestHost.CreateAsync();
		await host.EnableAsync();
		var draft = await host.Drafts.CreateAsync(Author, PrivateDescription, Token);
		await Assert.ThrowsAsync<ModelingRequestException>(() => host.Drafts.DeployAsync(Author, draft.Id, 1, Token));
		await host.Drafts.RequestApprovalAsync(Author, draft.Id, 1, Token);
		await Assert.ThrowsAsync<ModelingRequestException>(() => host.Drafts.DeployAsync(Author, draft.Id, 2, Token));
		Assert.Equal("MODEL-APPROVER", (await Assert.ThrowsAsync<ModelingRequestException>(() => host.Drafts.ApproveAsync(Author, draft.Id, 2, Token))).Code);
		Assert.Equal("MODEL-REVISION", (await Assert.ThrowsAsync<ModelingRequestException>(() => host.Drafts.ApproveAsync(Reviewer, draft.Id, 1, Token))).Code);
		await host.Drafts.ApproveAsync(Reviewer, draft.Id, 2, Token);
		var deployed = await host.Drafts.DeployAsync(Author, draft.Id, 3, Token);
		var repeated = await host.Drafts.DeployAsync(Author, draft.Id, 3, Token);
		Assert.Equal(ProcessModelDraftState.Deployed, repeated.State);
		Assert.Equal(deployed.DeployedDefinitionId, repeated.DeployedDefinitionId);
		Assert.Single(await host.Engine.ProcessDefinitions.ToListAsync(Token));
		Assert.False(await host.Engine.ModelingAuditRecords.AnyAsync(Token));
		var entries = await host.Audit.AuditLogs.AsNoTracking().OrderBy(a => a.Id).ToArrayAsync(Token);
		Assert.Equal(["modeling.create", "modeling.request-approval", "modeling.approve", "modeling.deploy"], entries.Select(e => e.Action), StringComparer.Ordinal);
		Assert.Equal(["author", "author", "reviewer", "author"], entries.Select(e => e.UserId), StringComparer.Ordinal);
		Assert.All(entries, entry =>
		{
			Assert.Equal("tenant-a", entry.TenantId);
			Assert.Equal(draft.Id.ToString("D"), entry.ResourceId);
			using var details = JsonDocument.Parse(entry.DetailsJson!);
			Assert.Equal(PrivateDescription.Length, details.RootElement.GetProperty("PromptLength").GetInt32());
			Assert.Equal(64, details.RootElement.GetProperty("PromptHash").GetString()!.Length);
			Assert.Equal(ProcessDraftGenerator.PromptVersion, details.RootElement.GetProperty("PromptVersion").GetString());
			Assert.Equal("fixture-model-v1", details.RootElement.GetProperty("ModelVersion").GetString());
			Assert.DoesNotContain(PrivateDescription, entry.DetailsJson, StringComparison.Ordinal);
		});
	}

	[Fact]
	public async Task FlagDefaultsOffAndQuotaUsesTheTenant()
	{
		await using var host = await ModelingDraftTestHost.CreateAsync();
		var off = await Assert.ThrowsAsync<ModelingRequestException>(() => host.Drafts.CreateAsync(Author, PrivateDescription, Token));
		Assert.Equal(503, off.StatusCode);
		await host.EnableAsync();
		for (var i = 0; i < 20; i++)
		{
			await host.Drafts.CreateAsync(Author, PrivateDescription, Token);
		}
		var limited = await Assert.ThrowsAsync<ModelingRequestException>(() => host.Drafts.CreateAsync(Reviewer, PrivateDescription, Token));
		Assert.Equal(429, limited.StatusCode);
		var other = await host.Drafts.CreateAsync(ModelingDraftTestHost.Actor(tenant: "tenant-b"), PrivateDescription, Token);
		Assert.Equal("tenant-b", other.TenantId);
	}

	[Fact]
	public async Task UnboundTaskCanBeSavedButCannotBeApprovedOrDeployed()
	{
		var xml = ModelingDraftTestHost.ValidXml.Replace("userTask", "serviceTask", StringComparison.Ordinal);
		await using var host = await ModelingDraftTestHost.CreateAsync(xml);
		await host.EnableAsync();
		var draft = await host.Drafts.CreateAsync(Author, PrivateDescription, Token);
		Assert.Equal(ProcessModelDraftState.Draft, draft.State);
		var issue = Assert.Single(await host.Drafts.ValidateAsync(Reviewer, draft.Id, Token));
		Assert.Equal(("MODEL-SERVICE-UNBOUND", "review"), (issue.Code, issue.ElementId));
		await Assert.ThrowsAsync<ModelingRequestException>(() => host.Drafts.RequestApprovalAsync(Author, draft.Id, 1, Token));
		await Assert.ThrowsAsync<ModelingRequestException>(() => host.Drafts.ApproveAsync(Reviewer, draft.Id, 1, Token));
		await Assert.ThrowsAsync<ModelingRequestException>(() => host.Drafts.DeployAsync(Reviewer, draft.Id, 1, Token));
		var rejected = await host.Drafts.RejectAsync(Reviewer, draft.Id, 1, Token);
		Assert.Equal(ProcessModelDraftState.Rejected, rejected.State);
		await Assert.ThrowsAsync<ModelingRequestException>(() => host.Drafts.DeployAsync(Reviewer, draft.Id, rejected.Revision, Token));
		Assert.False(await host.Engine.EngineDeployments.AnyAsync(Token));
	}

	[Fact]
	public void MigrationMatchesModelAndProducesSqlWithoutApplyingIt()
	{
		using var db = new BpmnDbContext(new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite("Data Source=:memory:").Options);
		Assert.False(db.Database.HasPendingModelChanges());
		var sql = db.GetService<IMigrator>().GenerateScript("20261105090000_EndpointOperationVariables", "20261130190235_ProcessModelDrafts");
		Assert.Contains("ProcessModelDrafts", sql, StringComparison.Ordinal);
		Assert.Contains("ModelingAuditRecords", sql, StringComparison.Ordinal);
		Assert.Contains("ai-modeling", sql, StringComparison.Ordinal);
	}

	[Theory]
	[InlineData("postgres", "uuid", "character varying(64)")]
	[InlineData("sqlserver", "uniqueidentifier", "nvarchar(64)")]
	public void GeneratesUpgradeAndRollbackSqlWithoutConnecting(string provider, string identifier, string tenantType)
	{
		var options = new DbContextOptionsBuilder<BpmnDbContext>();
		if (provider == "postgres")
		{
			options.UseNpgsql("Host=localhost;Database=script-only");
		}
		else
		{
			options.UseSqlServer("Server=localhost;Database=script-only;Integrated Security=true");
		}
		using var db = new BpmnDbContext(options.Options);
		var migrator = db.GetService<IMigrator>();
		const string old = "20261105090000_EndpointOperationVariables";
		const string current = "20261130190235_ProcessModelDrafts";
		var upgrade = migrator.GenerateScript(old, current);
		Assert.Contains(identifier, upgrade, StringComparison.OrdinalIgnoreCase);
		Assert.Contains(tenantType, upgrade, StringComparison.OrdinalIgnoreCase);
		if (provider == "sqlserver")
		{
			Assert.Contains("Latin1_General_100_BIN2", upgrade, StringComparison.Ordinal);
		}
		Assert.Contains("bigint", upgrade, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("ai-modeling", upgrade, StringComparison.Ordinal);
		var rollback = migrator.GenerateScript(current, old);
		Assert.Contains("DROP TABLE", rollback, StringComparison.OrdinalIgnoreCase);
		Assert.Contains("ai-modeling", rollback, StringComparison.Ordinal);
	}

	private static async Task<ProcessModelDraft> PrepareAsync(ProcessModelDraftService drafts, string action)
	{
		var draft = await drafts.CreateAsync(Author, PrivateDescription, Token);
		if (action is "approve" or "deploy")
		{
			draft = await drafts.RequestApprovalAsync(Author, draft.Id, draft.Revision, Token);
		}
		if (action == "deploy")
		{
			draft = await drafts.ApproveAsync(Reviewer, draft.Id, draft.Revision, Token);
		}
		return draft;
	}

	private static Task InvokeAsync(ProcessModelDraftService service, ClaimsPrincipal caller, string action, ProcessModelDraft draft) => action switch
	{
		"create" => service.CreateAsync(caller, PrivateDescription, Token),
		"get" => service.GetAsync(caller, draft.Id, Token),
		"validate" => service.ValidateAsync(caller, draft.Id, Token),
		"submit" => service.RequestApprovalAsync(caller, draft.Id, draft.Revision, Token),
		"approve" => service.ApproveAsync(caller, draft.Id, draft.Revision, Token),
		"reject" => service.RejectAsync(caller, draft.Id, draft.Revision, Token),
		"deploy" => service.DeployAsync(caller, draft.Id, draft.Revision, Token),
		_ => throw new ArgumentOutOfRangeException(nameof(action))
	};
}
