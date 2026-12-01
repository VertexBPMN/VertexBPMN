using VertexBPMN.Domain.Exceptions;
using VertexBPMN.Domain.Model.Bpmn;
using VertexBPMN.Engine.Parsing;

namespace VertexBPMN.Tests.Modeling;

public sealed class RepositoryBpmnRoundtripTests
{
	private const string FixtureDirectory = "tests/VertexBPMN.Tests/TestData";
	private const string StudioDefaultModel = "src/VertexBPMN.Studio/wwwroot/data/DefaultBpmn.xml";
	private const string ScriptDiagnostic = "Script element outside the BPMN model namespace detected";
	private static readonly Dictionary<string, string> RequiredRejections = new(StringComparer.Ordinal)
	{
		[FixtureDirectory + "/AI-Task-Agent-Example/Message Delivery Service.bpmn"] = ScriptDiagnostic,
		[FixtureDirectory + "/ScriptingDemoJs.bpmn"] = ScriptDiagnostic,
		[FixtureDirectory + "/BPMN_2.0_examples/OrderProcess.bpmn"] = "XML structure validation failed"
	};

	public static TheoryData<string, string> RejectedModels =>
		new(RequiredRejections.Select(item => (item.Key, item.Value)));

	public static TheoryData<string> Models
	{
		get
		{
			var root = FindRepositoryRoot();
			var fixtures = Directory.EnumerateFiles(Path.Combine(root, FixtureDirectory), "*.bpmn", SearchOption.AllDirectories)
				.Select(path => Path.GetRelativePath(root, path).Replace(Path.DirectorySeparatorChar, '/'));
			return new TheoryData<string>(fixtures.Append(StudioDefaultModel).Except(RequiredRejections.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal));
		}
	}

	[Theory]
	[MemberData(nameof(RejectedModels))]
	public async Task RequiredNegativeFixtureIsRejectedOnInput(string relativePath, string diagnostic)
	{
		var token = TestContext.Current.CancellationToken;
		var input = await File.ReadAllTextAsync(Path.Combine(FindRepositoryRoot(), relativePath), token);
		var parser = new BpmnParser(new BpmnParserOptions { RoundtripMode = BpmnRoundtripMode.Strict });
		var error = await Assert.ThrowsAsync<SecurityException>(() => parser.ParseAsync(input, token));
		Assert.True(error.Message.Contains(diagnostic, StringComparison.Ordinal), $"Unerwartete Ablehnungsursache für {relativePath}.");
		if (diagnostic != ScriptDiagnostic)
		{
			Assert.True(error.Message.Contains("'vertex'", StringComparison.Ordinal), "Die Parserdiagnose muss das ungebundene Präfix benennen.");
		}
	}

	[Theory]
	[MemberData(nameof(Models))]
	public async Task RepositoryModelSurvivesStrictRoundtrip(string relativePath)
	{
		var token = TestContext.Current.CancellationToken;
		var input = await File.ReadAllTextAsync(Path.Combine(FindRepositoryRoot(), relativePath), token);
		var parser = new BpmnParser(new BpmnParserOptions { RoundtripMode = BpmnRoundtripMode.Strict });
		try
		{
			var model = await parser.ParseAsync(input, token);
			var serialized = parser.Serialize(model);
			await parser.ParseAsync(serialized, token);
		}
		catch (SecurityException)
		{
			// Parser messages can contain fragments of fixture content.
			Assert.Fail($"Der sichere Parser hat {relativePath} beim Roundtrip abgewiesen.");
		}
	}

	private static string FindRepositoryRoot()
	{
		for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
		{
			if (File.Exists(Path.Combine(directory.FullName, "VertexBPMN.sln")))
			{
				return directory.FullName;
			}
		}
		throw new DirectoryNotFoundException("VertexBPMN.sln wurde über dem Testverzeichnis nicht gefunden.");
	}
}
