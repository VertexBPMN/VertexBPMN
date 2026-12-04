namespace VertexBPMN.Sdk.AiModels;

public sealed record AiModelTestResult(string Status, int LatencyMs, DateTime TestedAt, int? RetryAfterSeconds);
