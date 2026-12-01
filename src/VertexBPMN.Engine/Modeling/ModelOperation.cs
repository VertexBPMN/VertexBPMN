using System.Text.Json.Serialization;

namespace VertexBPMN.Engine.Modeling;

[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ModelOperation.AddTask), "AddTask")]
[JsonDerivedType(typeof(ModelOperation.ConnectElements), "ConnectElements")]
[JsonDerivedType(typeof(ModelOperation.CreateGateway), "CreateGateway")]
[JsonDerivedType(typeof(ModelOperation.UpdateCondition), "UpdateCondition")]
public abstract record ModelOperation(string ElementId)
{
	public sealed record AddTask(string ElementId, string ProcessId, string Name, string TaskType = "userTask") : ModelOperation(ElementId);
	public sealed record ConnectElements(string ElementId, string SourceId, string TargetId) : ModelOperation(ElementId);
	public sealed record CreateGateway(string ElementId, string ProcessId, string GatewayType) : ModelOperation(ElementId);
	public sealed record UpdateCondition(string ElementId, string Expression) : ModelOperation(ElementId);
}
