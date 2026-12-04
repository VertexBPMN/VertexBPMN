using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace VertexBPMN.Studio;

internal sealed class UiTestAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IHostEnvironment environment,
    IConfiguration configuration)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public new const string Scheme = "UiTest";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var role = environment.IsEnvironment("UiTest") ? configuration["StudioAuthentication:UiTestRole"] : null;
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, "ui-test-user"),
            new Claim(ClaimTypes.Name, "UI Test User"),
			new Claim(ClaimTypes.Role, role is "ReadOnly" or "ProcessManager" ? role : "Admin")
		], Scheme);

        var principal = new ClaimsPrincipal(identity);
        var properties = new AuthenticationProperties();
        if (environment.IsEnvironment("UiTest") && configuration.GetValue<bool>("StudioAuthentication:UiTestEnabled")
            && configuration["StudioAuthentication:UiTestAccessTokenFile"] is { Length: > 0 } tokenFile
            && Uri.TryCreate(configuration["ApiBaseUrl"], UriKind.Absolute, out var api) && api.IsLoopback)
        {
            await using var stream = new FileStream(tokenFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, useAsync: true);
            using var reader = new StreamReader(stream);
            var token = await reader.ReadToEndAsync(Context.RequestAborted);
            properties.StoreTokens([new AuthenticationToken { Name = "access_token", Value = token }]);
        }

        return AuthenticateResult.Success(new AuthenticationTicket(principal, properties, Scheme));
    }
}
