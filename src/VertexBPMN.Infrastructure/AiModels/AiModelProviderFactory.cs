using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;

namespace VertexBPMN.Infrastructure.AiModels;

public sealed class AiModelProviderFactory(
	[FromKeyedServices("LocalEndpoint")] HttpClient localClient,
	[FromKeyedServices("ApiKey")] HttpClient cloudClient,
	ICredentialService credentials, IOptions<ModelingOptions> options, TimeProvider clock)
{
	public AiModelProviderClient Create(AiModelConnection connection)
	{
		ArgumentNullException.ThrowIfNull(connection);
		AiModelTarget.ValidateProtocol(connection.Kind, connection.Protocol);
		var transport = connection.Kind == "LocalEndpoint" ? localClient : cloudClient;
		return new AiModelProviderClient(connection, transport, credentials, options, clock);
	}
}
