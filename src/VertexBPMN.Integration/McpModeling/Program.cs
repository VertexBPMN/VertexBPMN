using Microsoft.AspNetCore.Authentication.JwtBearer;
using ModelContextProtocol.AspNetCore;
using VertexBPMN.Api.Security;
using VertexBPMN.ServiceDefaults.Security;

namespace VertexBPMN.McpModeling;

internal static class Program
{
	public static void Main(string[] args) => BuildApplication(WebApplication.CreateBuilder(args)).Run();

	internal static WebApplication BuildApplication(WebApplicationBuilder builder)
	{
		var config = builder.Configuration;
		var authority = config["Jwt:Authority"];
		if (string.IsNullOrWhiteSpace(authority) &&
			(string.IsNullOrWhiteSpace(config["Jwt:Issuer"]) || string.IsNullOrWhiteSpace(config["Jwt:SecretKey"])))
		{
			throw new InvalidOperationException("Eine JWT-Authority oder einen signierenden Aussteller konfigurieren.");
		}
		var services = builder.Services;
		services.AddProductionSecurity(config);
		if (string.IsNullOrWhiteSpace(authority))
		{
			services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
				options.Events.OnTokenValidated = context =>
				{
					if (!VertexOidcClaims.TryNormalize(context.Principal!, out var reason))
					{
						context.Fail(reason);
					}
					return Task.CompletedTask;
				});
		}
		services.AddAuthorizationBuilder().AddPolicy("ModelingBearer", policy => policy
			.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme).RequireAuthenticatedUser()
			.RequireClaim(VertexOidcClaims.SubjectClaimType).RequireClaim(VertexOidcClaims.TenantClaimType)
			.RequireRole("Admin", "ProcessManager", "ReadOnly"));
		if (!Uri.TryCreate(config["Mcp:RuntimeApiBaseUrl"], UriKind.Absolute, out var address) ||
			(address.Scheme != Uri.UriSchemeHttps && (address.Scheme != Uri.UriSchemeHttp || !address.IsLoopback)) ||
			address.UserInfo.Length != 0 || address.Query.Length != 0 || address.Fragment.Length != 0)
		{
			throw new InvalidOperationException("Für Mcp:RuntimeApiBaseUrl HTTPS oder lokales HTTP konfigurieren.");
		}
		services.AddHttpContextAccessor();
		services.AddHttpClient<ModelingGateway>(client =>
		{
			client.BaseAddress = new UriBuilder(address) { Path = address.AbsolutePath.TrimEnd('/') + "/" }.Uri;
			client.MaxResponseContentBufferSize = 8 * 1024 * 1024;
		}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
		services.AddMcpServer().WithHttpTransport(o => o.SessionMode = HttpServerSessionMode.Stateless).WithTools<ModelingTools>();
		var app = builder.Build();
		app.UseRouting();
		app.UseAuthentication();
		app.UseAuthorization();
		app.Use(async (context, next) =>
		{
			if (context.Request.Path.StartsWithSegments("/mcp", StringComparison.OrdinalIgnoreCase) && context.User.Identity?.IsAuthenticated == true)
			{
				var status = await context.RequestServices.GetRequiredService<ModelingGateway>().CheckFlagAsync(context.RequestAborted);
				if (status != StatusCodes.Status200OK)
				{
					await Results.Problem(statusCode: status, title: "Die Modellierungswerkzeuge sind nicht verfügbar.").ExecuteAsync(context);
					return;
				}
			}
			await next(context);
		});
		app.MapMcp("/mcp").RequireAuthorization("ModelingBearer");
		return app;
	}
}
