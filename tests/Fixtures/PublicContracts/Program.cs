using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using VertexBPMN.Sdk;

namespace VertexBPMN.PublicContracts;

internal sealed partial class Probe : IDisposable
{
    private readonly string tenant = "public-" + Guid.NewGuid().ToString("N")[..12];
    private readonly HttpClient api;
    private readonly VertexBpmnClient sdk;
    private readonly string token;
    private readonly Uri grpc;

    internal Probe(Uri address, Uri grpcAddress)
    {
        grpc = grpcAddress;
        token = TokenFor(tenant, "Admin");
        api = new HttpClient(new CheckAnonymous()) { BaseAddress = address, Timeout = TimeSpan.FromSeconds(40) };
        api.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        sdk = new VertexBpmnClient(api, new VertexBpmnClientOptions { TenantId = tenant });
    }

    internal static async Task<int> Main(string[] args)
    {
        if (args.Length < 2 || !Uri.TryCreate(args[0], UriKind.Absolute, out var address) || !address.IsLoopback ||
            !Uri.TryCreate(args[1], UriKind.Absolute, out var grpcAddress) || !grpcAddress.IsLoopback)
        {
            throw new ArgumentException("Provide the two local qualification endpoints.");
        }
        using var probe = new Probe(address, grpcAddress);
        var cases = new Dictionary<string, Func<Task>>(StringComparer.OrdinalIgnoreCase)
        {
            ["runtime"] = probe.RuntimeAsync, ["triggers"] = probe.TriggersAsync, ["forms"] = probe.FormsAsync,
            ["connectors"] = probe.ConnectorsAsync, ["decisions"] = probe.DecisionsAsync, ["cases"] = probe.CasesAsync,
            ["applications"] = probe.ApplicationsAsync, ["import"] = probe.ImportAsync,
            ["identity"] = probe.IdentityAsync, ["tenantless-identity"] = probe.TenantlessIdentityAsync, ["grpc"] = probe.GrpcAsync
        };
        var unknown = args.Skip(2).Where(family => !cases.ContainsKey(family)).ToArray();
        if (unknown.Length > 0) { throw new ArgumentException("Unknown contract families: " + string.Join(", ", unknown)); }
        var failed = 0;
        foreach (var (name, run) in cases)
        {
            if (args.Length > 2 && !args.Skip(2).Contains(name, StringComparer.OrdinalIgnoreCase)) { continue; }
            try { await run(); Console.WriteLine($"PASS family {name}"); }
            catch (Exception error) { failed++; Console.WriteLine($"FAIL family {name} ({error.GetType().Name}) {error.Message}"); }
        }
        return failed == 0 ? 0 : 1;
    }

    private static string TokenFor(string tenantId, string role)
    {
        var key = Environment.GetEnvironmentVariable("VERTEXBPMN_PUBLIC_PROBE_KEY") ?? throw new InvalidOperationException("Missing ephemeral signing key.");
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = "vertex-public-contracts", Audience = "vertexbpmn-api", Expires = DateTime.UtcNow.AddHours(1),
            Claims = new Dictionary<string, object>(StringComparer.Ordinal)
            {
                ["sub"] = "probe-user", ["preferred_username"] = "probe-user", ["tenant_id"] = tenantId, [ClaimTypes.Role] = role,
                ["permission"] = new[] { "application.design", "application.publish", "application.read", "application.execute" }
            },
            SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(Encoding.UTF8.GetBytes(key)), SecurityAlgorithms.HmacSha256)
        });
    }

    private static T Required<T>(T? result) where T : class => result ?? throw new InvalidDataException("Expected an existing resource.");
    private static void Require(bool condition, string expected)
    {
        if (!condition) { throw new InvalidDataException(expected); }
    }
    private string Key(string kind) => kind + "-" + tenant;
    private static string Process(string key, string? task = null) =>
        $"<definitions xmlns='http://www.omg.org/spec/BPMN/20100524/MODEL' xmlns:camunda='http://camunda.org/schema/1.0/bpmn'><process id='{key}'><startEvent id='s'/><sequenceFlow id='a' sourceRef='s' targetRef='{(task is null ? "e" : "hold")}'/>{task}{(task is null ? "" : "<sequenceFlow id='b' sourceRef='hold' targetRef='e'/>")}<endEvent id='e'/></process></definitions>";
    public void Dispose() => api.Dispose();

    private sealed class CheckAnonymous : DelegatingHandler
    {
        internal CheckAnonymous() : base(new SocketsHttpHandler { AllowAutoRedirect = false }) { }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            using var anonymous = new HttpRequestMessage(request.Method, request.RequestUri);
            if (request.Content is { } content)
            {
                anonymous.Content = new ByteArrayContent(await content.ReadAsByteArrayAsync(cancellationToken));
                anonymous.Content.Headers.ContentType = content.Headers.ContentType;
            }
            using var denied = await base.SendAsync(anonymous, cancellationToken);
            var path = request.RequestUri!.AbsolutePath;
            Require(denied.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden,
                $"Anonymous {request.Method} {path} returned {(int)denied.StatusCode}.");
            var response = await base.SendAsync(request, cancellationToken);
            Console.WriteLine($"HTTP {request.Method} {path} authorized={(int)response.StatusCode} anonymous={(int)denied.StatusCode}");
            return response;
        }
    }
}
