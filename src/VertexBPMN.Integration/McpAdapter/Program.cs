using System.Buffers;
using System.Net.WebSockets;
using System.Text;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Serilog;
using VertexBPMN.Api.Security;
using VertexBPMN.ServiceDefaults.Security;

namespace VertexBPMN.McpAdapter;

internal static class Program
{
	internal const int MaxRpcRequestBytes = 256 * 1024;
	private const string McpPolicy = "McpTenantAccess";
	private const char UriPathSeparator = '/';

	public static void Main(string[] args) => BuildApplication(WebApplication.CreateBuilder(args)).Run();

	public static WebApplication BuildApplication(WebApplicationBuilder builder)
	{
		builder.Host.UseSerilog((_, configuration) => configuration.WriteTo.Console());
		builder.Services.AddMcpAdapterTelemetry(builder.Configuration);
		ConfigureAuthentication(builder.Services, builder.Configuration);
		var api = GetRuntimeApiBaseAddress(builder.Configuration);
		builder.Services.AddHttpContextAccessor();
		builder.Services.AddHttpClient<McpServer>(client =>
		{
			client.BaseAddress = api;
			client.MaxResponseContentBufferSize = 8 * 1024 * 1024;
		}).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });

		var app = builder.Build();
		app.UseWebSockets();
		app.UseAuthentication();
		app.UseAuthorization();
		app.MapPost("/mcp/jsonrpc", HandleHttpAsync).RequireAuthorization(McpPolicy);
		app.Map("/mcp/ws", HandleWebSocketAsync).RequireAuthorization(McpPolicy);
		return app;
	}

	private static void ConfigureAuthentication(IServiceCollection services, ConfigurationManager configuration)
	{
		var hasAuthority = !string.IsNullOrWhiteSpace(configuration["Jwt:Authority"]);
		if (!hasAuthority && (string.IsNullOrWhiteSpace(configuration["Jwt:Issuer"]) || string.IsNullOrWhiteSpace(configuration["Jwt:SecretKey"])))
		{
			throw new InvalidOperationException("Configure Jwt:Authority or both Jwt:Issuer and Jwt:SecretKey for the MCP adapter.");
		}

		services.AddProductionSecurity(configuration);
		if (!hasAuthority)
		{
			services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
				options.Events.OnTokenValidated = context =>
				{
					if (!VertexOidcClaims.TryNormalize(context.Principal!, out var error))
					{
						context.Fail(error);
					}

					return Task.CompletedTask;
				});
		}

		services.AddAuthorizationBuilder().AddPolicy(McpPolicy, policy => policy
			.AddAuthenticationSchemes(JwtBearerDefaults.AuthenticationScheme)
			.RequireAuthenticatedUser()
			.RequireClaim(VertexOidcClaims.TenantClaimType)
			.RequireRole("ReadOnly", "ProcessManager", "Admin"));
	}

	private static Uri GetRuntimeApiBaseAddress(ConfigurationManager configuration)
	{
		if (!Uri.TryCreate(configuration["Mcp:RuntimeApiBaseUrl"], UriKind.Absolute, out var uri)
			|| (uri.Scheme != Uri.UriSchemeHttps && (uri.Scheme != Uri.UriSchemeHttp || !uri.IsLoopback))
			|| uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
		{
			throw new InvalidOperationException("Mcp:RuntimeApiBaseUrl must name an HTTPS runtime API or a loopback HTTP API.");
		}

		return uri.AbsolutePath.EndsWith(UriPathSeparator, StringComparison.Ordinal)
			? uri
			: new UriBuilder(uri) { Path = uri.AbsolutePath + UriPathSeparator }.Uri;
	}

	private static async Task<IResult> HandleHttpAsync(HttpContext context, McpServer server)
	{
		if (context.Request.ContentLength > MaxRpcRequestBytes)
		{
			return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
		}

		var bytes = new ArrayBufferWriter<byte>();
		var body = context.Request.Body;
		int count;
		do
		{
			var remaining = MaxRpcRequestBytes - bytes.WrittenCount + 1;
			var chunk = Math.Min(4096, remaining);
			count = await body.ReadAsync(bytes.GetMemory(chunk)[..chunk], context.RequestAborted);
			bytes.Advance(count);
			if (bytes.WrittenCount > MaxRpcRequestBytes)
			{
				return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
			}
		}
		while (count != 0);

		var response = await server.HandleJsonRpcAsync(Encoding.UTF8.GetString(bytes.WrittenSpan), context.User, allowStreaming: false, context.RequestAborted);
		return Results.Json(response.Payload);
	}

	private static async Task HandleWebSocketAsync(HttpContext context, McpServer server)
	{
		if (!context.WebSockets.IsWebSocketRequest)
		{
			context.Response.StatusCode = StatusCodes.Status400BadRequest;
			return;
		}

		var authentication = await context.AuthenticateAsync(JwtBearerDefaults.AuthenticationScheme);
		var remaining = authentication.Properties?.ExpiresUtc - DateTimeOffset.UtcNow;
		if (remaining is null || remaining <= TimeSpan.Zero)
		{
			context.Response.StatusCode = StatusCodes.Status401Unauthorized;
			return;
		}

		using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
		// A socket must reconnect with a fresh ticket by the end of the JWT lifetime.
		var maximumTimerInterval = TimeSpan.FromMilliseconds(uint.MaxValue - 1);
		lifetime.CancelAfter(remaining < maximumTimerInterval ? remaining.Value : maximumTimerInterval);
		using var socket = await context.WebSockets.AcceptWebSocketAsync();
		try
		{
			await McpWebSocket.RunAsync(socket, server, context.User, lifetime);
		}
		catch (OperationCanceledException) when (lifetime.IsCancellationRequested)
		{
			// The peer disconnected or the ticket expired.
		}
	}
}
