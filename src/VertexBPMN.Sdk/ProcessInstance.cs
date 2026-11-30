using System.Text.Json.Serialization;

namespace VertexBPMN.Sdk;

public sealed record ProcessInstance(
    Guid Id,
    string BusinessKey,
    string ProcessDefinitionId,
    string ProcessDefinitionKey,
    string TenantId,
    string State,
    IDictionary<string, object?>? Variables)
{
    public string BusinessKey { get; init; } = BusinessKey ?? string.Empty;
    public string ProcessDefinitionKey { get; init; } = ProcessDefinitionKey ?? string.Empty;
    public string TenantId { get; init; } = TenantId ?? string.Empty;

    // Runtime and trigger responses name the model key processId. Other API responses use processDefinitionKey.
    [JsonInclude, JsonPropertyName("processId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWriting)]
    internal string? RuntimeProcessId
    {
        get => ProcessDefinitionKey;
        init
        {
            if (string.IsNullOrEmpty(ProcessDefinitionKey) && value is not null)
            {
                ProcessDefinitionKey = value;
            }
        }
    }
}
