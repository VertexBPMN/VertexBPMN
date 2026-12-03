using VertexBPMN.Application.Modeling;
using VertexBPMN.Domain.Entities;

namespace VertexBPMN.Engine.Modeling;

/// <summary>Holds the authenticated feature context for a single modeling operation and its repairs.</summary>
public sealed class ModelingLlmScope
{
	private readonly AsyncLocal<Operation?> _current = new();
	internal Operation? Current => _current.Value;

	public IDisposable Enter(string tenantId, string featureKey)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);
		ArgumentException.ThrowIfNullOrWhiteSpace(featureKey);
		var operation = new Operation(this, Current, tenantId, featureKey);
		_current.Value = operation;
		return operation;
	}

	internal sealed class Operation(ModelingLlmScope owner, Operation? previous, string tenantId, string featureKey) : IDisposable
	{
		private (Guid Id, string Kind, string Protocol, string Endpoint, string Model)? _target;
		internal string TenantId => tenantId;
		internal string FeatureKey => featureKey;
		internal string? ModelVersion { get; private set; }

		internal void Select(AiModelConnection? connection, string fallbackModel)
		{
			(Guid Id, string Kind, string Protocol, string Endpoint, string Model)? target = connection is null ? null :
				(connection.Id, connection.Kind, connection.Protocol, connection.BaseUrl, connection.Model);
			// A repair must not send a previous provider's response to a newly assigned destination.
			if (ModelVersion is not null && _target != target)
			{
				throw new ModelingProviderException();
			}
			_target = target;
			ModelVersion = connection?.Model ?? fallbackModel;
		}

		public void Dispose()
		{
			if (ReferenceEquals(owner.Current, this))
			{
				owner._current.Value = previous;
			}
		}
	}
}
