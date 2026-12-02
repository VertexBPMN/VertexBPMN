namespace VertexBPMN.Tests.Acceptance;

// The routing assertions exercise Jint's 100 ms wall-clock deadline, including cold CLR member access.
[CollectionDefinition(nameof(N8nConditionExecutionCollection), DisableParallelization = true)]
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Public xUnit collection definition for test discovery.")]
public sealed class N8nConditionExecutionCollection;
