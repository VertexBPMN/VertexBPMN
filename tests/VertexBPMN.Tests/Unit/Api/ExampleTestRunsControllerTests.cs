using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using Moq;
using VertexBPMN.Api.Controllers;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;

namespace VertexBPMN.Tests.Unit.Api;

public sealed class ExampleTestRunsControllerTests
{
	[Theory]
	[InlineData(true, true)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public async Task StartsOnlyTheConfiguredVersionOwnedByTheCallerTenant(bool configured, bool sameTenant)
	{
		var draftId = Guid.NewGuid();
		var tenant = Guid.NewGuid().ToString();
		var definition = new ProcessDefinition { Id = Guid.NewGuid(), TenantId = sameTenant ? tenant : Guid.NewGuid().ToString() };
		using var config = new ConfigurationManager();
		if (configured)
		{
			config[$"Playground:ExampleTestRuns:{tenant}:{draftId}:DefinitionId"] = definition.Id.ToString();
		}
		var repository = new Mock<IRepositoryService>();
		var runtime = new Mock<IRuntimeService>(MockBehavior.Strict);
		var token = TestContext.Current.CancellationToken;
		repository.Setup(r => r.GetByIdAsync(definition.Id, token)).ReturnsAsync(definition);
		var variables = new Dictionary<string, object>(StringComparer.Ordinal) { ["score"] = 70 };
		var requestId = Guid.NewGuid();
		var key = $"studio-test-{draftId:N}-{requestId:N}";
		var instance = new ProcessInstance { Id = Guid.NewGuid(), State = "Completed" };
		if (configured && sameTenant)
		{
			runtime.Setup(r => r.StartProcessByIdAsync(definition.Id, variables, key, tenant, key, token)).ReturnsAsync(instance);
		}
		var controller = new ExampleTestRunsController(config, repository.Object, runtime.Object)
		{
			ControllerContext = new ControllerContext
			{
				HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("tenant_id", tenant)], "Test")) }
			}
		};
		var result = await controller.Start(draftId, variables, requestId, token);
		if (configured && sameTenant)
		{
			var ok = Assert.IsType<OkObjectResult>(result.Result);
			Assert.Equal(new ExampleTestRunsController.ExampleRun(instance.Id, instance.State), ok.Value);
		}
		else
		{
			Assert.IsType<NotFoundResult>(result.Result);
		}
		runtime.VerifyAll();
	}
}
