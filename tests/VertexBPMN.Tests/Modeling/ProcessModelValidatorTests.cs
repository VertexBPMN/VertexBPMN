using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using VertexBPMN.Domain.Model.Bpmn;
using VertexBPMN.Engine.Execution;
using VertexBPMN.Engine.Modeling;
using VertexBPMN.Engine.Parsing;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Tests.Modeling;

public sealed class ProcessModelValidatorTests
{
	private const string Start = """<startEvent id="start"/>""";
	private const string End = """<endEvent id="end"/>""";
	private const string Direct = """<sequenceFlow id="direct" sourceRef="start" targetRef="end"/>""";
	private const string Enter = """<sequenceFlow id="enter" sourceRef="start" targetRef="work"/>""";
	private const string Leave = """<sequenceFlow id="leave" sourceRef="work" targetRef="end"/>""";
	private const string User = """<userTask id="work"/>""";

	[Theory]
	[InlineData(Start + Direct + End)]
	[InlineData(Start + Enter + User + Leave + End)]
	[InlineData(Start + Enter + """<parallelGateway id="work"/>""" + Leave + End)]
	public async Task ValidModelsPassAllFourStages(string body)
	{
		Assert.Empty(await ValidateAsync(Wrap(body)));
	}

	[Theory]
	[InlineData("<!-- XML-Kommentar -->")]
	[InlineData("<?modeling fixture?>")]
	[InlineData("\n\t")]
	public async Task ValidXmlVariantsPassTheSyntaxStage(string prefix)
	{
		Assert.Empty(await ValidateAsync(prefix + Wrap(Start + Direct + End)));
	}

	[Theory]
	[InlineData("first_step")]
	[InlineData("task-02")]
	[InlineData("Prüfung")]
	public async Task ReferencesResolveForValidXmlNames(string id)
	{
		var body = (Start + Enter + User + Leave + End).Replace("work", id, StringComparison.Ordinal);
		Assert.Empty(await ValidateAsync(Wrap(body)));
	}

	[Theory]
	[InlineData("default", "end")]
	[InlineData("default", "work")]
	[InlineData("first", "end")]
	public async Task ConditionalGatewaysWithAnExitCanFinish(string defaultFlow, string alternateTarget)
	{
		var body = Start + Enter + $"""<exclusiveGateway id="work" default="{defaultFlow}"/>""" +
			$"""<sequenceFlow id="first" sourceRef="work" targetRef="{alternateTarget}"><conditionExpression>false</conditionExpression></sequenceFlow>""" +
			"""<sequenceFlow id="default" sourceRef="work" targetRef="end"><conditionExpression>false</conditionExpression></sequenceFlow>""" + End;
		Assert.Empty(await ValidateAsync(Wrap(body)));
	}

	[Fact]
	public async Task UnboundServiceTaskAlsoBlocksWhenSimulationWouldTakeAnotherPath()
	{
		const string body = Start + Enter + """<exclusiveGateway id="work" default="leave"/>""" + Leave +
			"""<sequenceFlow id="branch" sourceRef="work" targetRef="service"><conditionExpression>false</conditionExpression></sequenceFlow>""" +
			"""<serviceTask id="service"/><sequenceFlow id="return" sourceRef="service" targetRef="end"/>""" + End;
		var error = Assert.Single(await ValidateAsync(Wrap(body)));
		Assert.Equal(("MODEL-SERVICE-UNBOUND", "service", ValidationSeverity.Error), (error.Code, error.ElementId, error.Severity));
	}

	[Theory]
	[InlineData("")]
	[InlineData("<definitions")]
	[InlineData("<a/><b/>")]
	[InlineData("<!DOCTYPE example><example/>")]
	[InlineData("<!DOCTYPE example SYSTEM 'urn:fixture:unresolvable'><example/>")]
	public async Task InvalidXmlReturnsOnlySafeSyntaxDiagnostic(string xml)
	{
		var error = Assert.Single(await ValidateAsync(xml));
		Assert.Equal(("MODEL-XML-SYNTAX", "Syntax"), (error.Code, error.Category));
	}

	[Fact]
	public async Task LimitsCountUtf8BytesAndEveryXmlElement()
	{
		var xml = Wrap(Start + Direct + End).Replace("id=\"start\"", "name=\"Prüfen\" id=\"start\"", StringComparison.Ordinal);
		Assert.Empty(await ValidateAsync(xml, new ModelingXmlLimits(MaxElements: 5)));
		Assert.Equal("MODEL-XML-ELEMENTS", Assert.Single(await ValidateAsync(xml, new ModelingXmlLimits(MaxElements: 4))).Code);
		Assert.Equal("MODEL-XML-SIZE", Assert.Single(await ValidateAsync(xml, new ModelingXmlLimits(MaxBytes: xml.Length))).Code);
		Assert.Equal("MODEL-XML-ELEMENTS", Assert.Single(await ValidateAsync(Wrap(string.Concat(Enumerable.Repeat("<item/>", 499))))).Code);
		Assert.Equal("MODEL-XML-SIZE", Assert.Single(await ValidateAsync(new string(' ', (512 * 1024) + 1))).Code);
	}

	[Theory]
	[InlineData(Start + Start + End, "MODEL-ID-DUPLICATE", "start")]
	[InlineData(Start + Enter + End, "DEP-FLOW-ENDPOINT", "enter")]
	[InlineData(Start + Direct + End + """<sequenceFlow id="back" sourceRef="end" targetRef="start"/>""", "MODEL-EVENT-DIRECTION", "back")]
	[InlineData(Start + "<userTask/>" + End, "MODEL-ID-MISSING", "process")]
	[InlineData(Start + Enter + """<exclusiveGateway id="work" default="enter"/>""" + Leave + End, "MODEL-DEFAULT-REF", "work")]
	public async Task StructuralFailuresStopBeforeSimulation(string body, string code, string id)
	{
		var issues = await ValidateAsync(Wrap(body));
		Assert.Contains(issues, d => (d.Category, d.Code, d.ElementId) == ("Structure", code, id));
	}

	[Theory]
	[InlineData(User + Leave + End, "MODEL-START", "process")]
	[InlineData(Start + Enter + User + End, "MODEL-OUTGOING", "work")]
	[InlineData(Start + Direct + End + User, "DEP-UNREACHABLE-NODE", "work")]
	[InlineData(Start + Enter + User + """<sequenceFlow id="back" sourceRef="work" targetRef="work"/>""" + End, "MODEL-DEAD-END", "work")]
	[InlineData(Start + Enter + """<exclusiveGateway id="work" default="leave"/>""" + Leave + """<sequenceFlow id="second" sourceRef="work" targetRef="end"/>""" + End, "DEP-GATEWAY-CONDITION", "second")]
	public async Task SemanticFailuresPointToTheirElement(string body, string code, string id)
	{
		Assert.Contains(await ValidateAsync(Wrap(body)), d => (d.Category, d.Code, d.ElementId) == ("Semantics", code, id));
	}

	[Theory]
	[InlineData(Start + Enter + """<serviceTask id="work"/>""" + Leave + End, "MODEL-SERVICE-UNBOUND", "work")]
	[InlineData(Start + Enter + """<exclusiveGateway id="work"/>""" +
		"""<sequenceFlow id="first" sourceRef="work" targetRef="end"><conditionExpression>false</conditionExpression></sequenceFlow>""" +
		"""<sequenceFlow id="second" sourceRef="work" targetRef="end"><conditionExpression>false</conditionExpression></sequenceFlow>""" + End, "MODEL-RUN-BLOCKED", "process")]
	[InlineData(Start + Enter + """<exclusiveGateway id="work" default="leave"/><parallelGateway id="join"/>""" +
		"""<sequenceFlow id="leave" sourceRef="work" targetRef="join"/>""" +
		"""<sequenceFlow id="other" sourceRef="work" targetRef="join"><conditionExpression>false</conditionExpression></sequenceFlow>""" +
		"""<sequenceFlow id="finish" sourceRef="join" targetRef="end"/>""" + End, "MODEL-RUN-INCOMPLETE", null)]
	public async Task DryRunRejectsExecutionBlockers(string body, string code, string? id)
	{
		var error = Assert.Single(await ValidateAsync(Wrap(body)));
		Assert.Equal(("DryRun", code, ValidationSeverity.Error), (error.Category, error.Code, error.Severity));
		Assert.False(string.IsNullOrWhiteSpace(error.ElementId));
		if (id is not null)
		{
			Assert.Equal(id, error.ElementId);
		}
	}

	[Fact]
	public async Task DryRunCreatesNoRuntimeRecords()
	{
		var token = TestContext.Current.CancellationToken;
		await using var connection = new SqliteConnection("Data Source=:memory:");
		await connection.OpenAsync(token);
		await using var db = new BpmnDbContext(new DbContextOptionsBuilder<BpmnDbContext>().UseSqlite(connection).Options);
		await db.Database.EnsureCreatedAsync(token);
		await using var changes = connection.CreateCommand();
		changes.CommandText = "SELECT total_changes()";
		var before = await changes.ExecuteScalarAsync(token);
		Assert.Empty(await ValidateAsync(Wrap(Start + Enter + User + Leave + End)));
		Assert.Equal(before, await changes.ExecuteScalarAsync(token));
		Assert.Empty(await db.ProcessInstances.ToListAsync(token));
		Assert.Empty(await db.Tasks.ToListAsync(token));
	}

	private static string Wrap(string body) =>
		$"""<definitions xmlns="http://www.omg.org/spec/BPMN/20100524/MODEL"><process id="process">{body}</process></definitions>""";

	private static Task<IReadOnlyList<ValidationDiagnostic>> ValidateAsync(string xml, ModelingXmlLimits? limits = null)
	{
		var parser = new BpmnParser();
		var simulator = new DeterministicSimulationService(parser, NullLogger<DeterministicSimulationService>.Instance);
		return new ProcessModelValidator(parser, simulator, limits ?? new ModelingXmlLimits())
			.ValidateAsync(xml, TestContext.Current.CancellationToken);
	}
}
