using System.Text.Json.Serialization;

namespace VertexBPMN.Sdk.AiModels;

public sealed record AiModelSettingsWrite([property: JsonRequired] bool LocalOnly, [property: JsonRequired] long ExpectedVersion);
