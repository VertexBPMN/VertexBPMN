using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using VertexBPMN.Sdk;

// Use as Program.cs in a console project referencing VertexBPMN.Sdk.
// Run with: dotnet run -- <API base URL> <path to a BPMN model>
if (args.Length != 2)
{
	Console.Error.WriteLine("Expected an API base URL and a BPMN file path.");
	return 1;
}

using var http = new HttpClient { BaseAddress = new Uri(args[0], UriKind.Absolute) };
var client = new VertexBpmnClient(http, new VertexBpmnClientOptions
{
	BearerToken = Environment.GetEnvironmentVariable("VERTEXBPMN_TOKEN"),
	ApiKey = Environment.GetEnvironmentVariable("VERTEXBPMN_API_KEY"),
	TenantId = Environment.GetEnvironmentVariable("VERTEXBPMN_TENANT_ID")
});

var xml = await File.ReadAllTextAsync(args[1]);
var definition = await client.DeployProcessAsync(xml, Path.GetFileNameWithoutExtension(args[1]))
	?? throw new InvalidOperationException("The API returned no process definition.");
var instance = await client.StartProcessAsync(definition.Key, new Dictionary<string, object?> { ["key"] = "value" })
	?? throw new InvalidOperationException("The API returned no process instance.");
var current = await client.GetProcessInstanceAsync(instance.Id)
	?? throw new InvalidOperationException($"Process instance {instance.Id} could not be found.");

Console.WriteLine($"Instance {current.Id}: {current.State}");
return 0;
