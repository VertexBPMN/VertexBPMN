namespace VertexBPMN.Examples.EmbeddedWorkflow;

internal static class Program
{
	public static async Task<int> Main(string[] args)
	{
		var directory = Directory.CreateTempSubdirectory("VertexBPMN-Embedded-");
		try
		{
			await using var app = EmbeddedWorkflowHost.Build(args, directory);
			await EmbeddedWorkflowHost.InitializeAsync(app.Services, app.Lifetime.ApplicationStopping);
			await app.StartAsync();
			var instance = await EmbeddedWorkflowHost.RunExampleAsync(app.Services, app.Lifetime.ApplicationStopping);
			Console.WriteLine($"Prozess {instance.Id:D}: {instance.Status}");
			if (args.Contains("--once", StringComparer.Ordinal))
			{
				app.Lifetime.StopApplication();
			}
			await app.WaitForShutdownAsync();
			return instance.Status == VertexBPMN.Domain.Entities.ProcessInstanceStatus.Completed ? 0 : 1;
		}
		finally
		{
			directory.Delete(recursive: true);
		}
	}
}
