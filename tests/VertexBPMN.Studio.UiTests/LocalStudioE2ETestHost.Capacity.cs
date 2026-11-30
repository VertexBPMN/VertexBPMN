using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Npgsql;
using Xunit;

namespace VertexBPMN.Studio.UiTests;

public sealed partial class LocalStudioE2ETestHost
{
    private string? _capacityAdminToken;
    private string? _capacityBpmnConnection;
    internal static bool CapacityEnabled => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("VERTEXBPMN_CAPACITY_RESULTS"));
    internal static string CapacityResults => RequiredEnvironment("VERTEXBPMN_CAPACITY_RESULTS");

    private async Task ConfigureCapacityAsync(Dictionary<string, string?> api, Dictionary<string, string?> studio, string connection)
    {
        const string authority = "http://localhost:58080/realms/vertexbpmn";
        foreach (var environment in new[] { api, studio })
        {
            environment["ASPNETCORE_ENVIRONMENT"] = "OidcTest";
            environment["DOTNET_ENVIRONMENT"] = "OidcTest";
            environment["OperationalMode"] = "OidcTest";
            environment["DOTNET_STARTUP_HOOKS"] = RequiredEnvironment("VERTEXBPMN_CAPACITY_HOOK");
        }
        api["Jwt__Authority"] = authority;
        api["Jwt__Issuer"] = authority;
        api["Jwt__RequireHttpsMetadata"] = "false";
        api.Remove("Jwt__SecretKey");
        studio["StudioAuthentication__UiTestEnabled"] = "false";
        studio.Remove("StudioAuthentication__UiTestAccessTokenFile");
        var clientSecret = RequiredEnvironment("VERTEXBPMN_KEYCLOAK_STUDIO_CLIENT_SECRET");
        studio["StudioAuthentication__ClientSecret"] = clientSecret;
        studio["DataProtection__KeyRingPath"] = Path.Combine(_workingDirectory!, "oidc-keyring");
        _capacityBpmnConnection = connection;
        using var http = new HttpClient();
        using var form = new FormUrlEncodedContent(new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["grant_type"] = "password", ["client_id"] = "vertexbpmn-security-test", ["client_secret"] = clientSecret,
            ["username"] = "vertexbpmn-admin", ["password"] = RequiredEnvironment("VERTEXBPMN_KEYCLOAK_TEST_USER_PASSWORD")
        });
        using var response = await http.PostAsync(new Uri(authority + "/protocol/openid-connect/token"), form, TestContext.Current.CancellationToken);
        response.EnsureSuccessStatusCode();
        var token = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        _capacityAdminToken = token.GetProperty("access_token").GetString() ?? throw new InvalidDataException("No fixture access token.");
    }

    internal async Task RecordCapacityDatabaseAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(_capacityBpmnConnection);
        await connection.OpenAsync(cancellationToken);
        await using var query = connection.CreateCommand();
        query.CommandText = """
            SELECT (SELECT COUNT(*) FROM "EventSubscriptions" WHERE "State" = 'Active'),
                   (SELECT COUNT(*) FROM "RuntimeOutbox" WHERE "State" IN ('Pending', 'InFlight')),
                   (SELECT COUNT(*) FROM "RuntimeOutbox" WHERE "State" = 'DeadLetter')
            """;
        await using var writer = new StreamWriter(Path.Combine(CapacityResults, "database.csv")) { AutoFlush = true };
        await writer.WriteLineAsync("utc,active_subscriptions,outbox_pending,outbox_failed".AsMemory(), cancellationToken);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        do
        {
            await using var row = await query.ExecuteReaderAsync(cancellationToken);
            await row.ReadAsync(cancellationToken);
            var line = string.Create(CultureInfo.InvariantCulture, $"{DateTime.UtcNow:O},{row.GetInt64(0)},{row.GetInt64(1)},{row.GetInt64(2)}");
            await writer.WriteLineAsync(line.AsMemory(), cancellationToken);
        }
        while (await timer.WaitForNextTickAsync(cancellationToken));
    }
}
