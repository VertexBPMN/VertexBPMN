using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VertexBPMN.Application.Modeling;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.Persistence.Services;

namespace VertexBPMN.Infrastructure.AiModels;

public sealed partial class AiModelProviderClient(AiModelConnection connection, HttpClient http, ICredentialService credentials,
	IOptions<ModelingOptions> options, TimeProvider clock) : IModelingLlmClient
{
	[System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "S6418", Justification = "This is the public credential type identifier. The secret value is loaded from the tenant credential store for each request.")]
	public const string CredentialType = "ai-model-api-key";
	public const string SecretKey = "apiKey";

	private enum Output { Text, Json, Probe }

	public string ModelVersion => connection.Model;

	public Task<string> CompleteAsync(string systemInstructions, string userData, CancellationToken cancellationToken) =>
		SendAsync(systemInstructions, userData, Output.Text, cancellationToken);

	public Task<string> CompleteJsonAsync(string systemInstructions, string userData, CancellationToken cancellationToken) =>
		SendAsync(systemInstructions, userData, Output.Json, cancellationToken);

	public async Task ProbeAsync(CancellationToken token) => _ = await SendAsync(string.Empty, "OK", Output.Probe, token);

	private async Task<string> SendAsync(string instructions, string userData, Output output, CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		AiModelTarget.ValidateProtocol(connection.Kind, connection.Protocol);
		if (string.IsNullOrWhiteSpace(ModelVersion))
		{
			throw new AiModelProviderException(AiModelProviderFailure.ModelNotFound);
		}
		var timeout = GetTimeout(output);
		using var deadline = new CancellationTokenSource(timeout, clock);
		using var linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
		try
		{
			return await ReadCompletionAsync(instructions, userData, output, linked.Token);
		}
		catch (OperationCanceledException)
		{
			cancellationToken.ThrowIfCancellationRequested();
			throw new AiModelProviderException(AiModelProviderFailure.Timeout);
		}
		catch (HttpRequestException error) when (error.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
		{
			throw new AiModelProviderException(AiModelProviderFailure.ResponseTooLarge);
		}
		catch (Exception error) when (error is JsonException or ModelingProviderException or InvalidOperationException)
		{
			throw new AiModelProviderException(AiModelProviderFailure.InvalidResponse);
		}
		catch (Exception error) when (error is HttpRequestException or IOException or AiModelEndpointException or UriFormatException)
		{
			throw new AiModelProviderException(AiModelProviderFailure.Network);
		}
	}

	private TimeSpan GetTimeout(Output output)
	{
		var timeout = options.Value.GenerationTimeout;
		if (connection.TimeoutSeconds is { } seconds && TimeSpan.FromSeconds(seconds) < timeout)
		{
			timeout = TimeSpan.FromSeconds(seconds);
		}
		if (output == Output.Probe && timeout > TimeSpan.FromSeconds(10))
		{
			timeout = TimeSpan.FromSeconds(10);
		}
		if (timeout <= TimeSpan.Zero)
		{
			throw new AiModelProviderException(AiModelProviderFailure.Timeout);
		}
		return timeout;
	}

	private async Task<string> ReadCompletionAsync(string instructions, string userData, Output output, CancellationToken token)
	{
		using var request = CreateRequest(instructions, userData, output);
		string? secret = null;
		if (connection.Kind == "ApiKey")
		{
			secret = await ReadSecretAsync(token);
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
		}
		using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
		if (!response.IsSuccessStatusCode)
		{
			throw ProviderError(response);
		}
		await response.Content.LoadIntoBufferAsync(options.Value.MaxResponseBytes, token);
		await using var stream = await response.Content.ReadAsStreamAsync(token);
		using var body = await JsonDocument.ParseAsync(stream, cancellationToken: token);
		var content = ReadResponse(body.RootElement, output);
		if ((output != Output.Probe && string.IsNullOrWhiteSpace(content)) ||
			(secret is not null && content.Contains(secret, StringComparison.Ordinal)))
		{
			throw new AiModelProviderException(AiModelProviderFailure.InvalidResponse);
		}
		if (output == Output.Json)
		{
			JsonDocument.Parse(content).Dispose();
		}
		return content;
	}

	private async Task<string> ReadSecretAsync(CancellationToken token)
	{
		if (string.IsNullOrWhiteSpace(connection.CredentialId))
		{
			throw new AiModelProviderException(AiModelProviderFailure.Authentication);
		}
		try
		{
			var metadata = await credentials.GetAsync(connection.TenantId, connection.CredentialId, token);
			if (metadata?.Type != CredentialType || metadata.TenantId != connection.TenantId || metadata.Id != connection.CredentialId)
			{
				throw new AiModelProviderException(AiModelProviderFailure.Authentication);
			}
			var value = await credentials.ResolveSecretAsync(connection.TenantId, connection.CredentialId, SecretKey, token);
			if (string.IsNullOrWhiteSpace(value) || value.Any(character => !char.IsAscii(character) || char.IsControl(character) || char.IsWhiteSpace(character)))
			{
				throw new AiModelProviderException(AiModelProviderFailure.Authentication);
			}
			return value;
		}
		catch (Exception error) when (error is CredentialProtectionException or CryptographicException or JsonException or
			InvalidOperationException or FormatException or KeyNotFoundException or DbUpdateConcurrencyException)
		{
			throw new AiModelProviderException(AiModelProviderFailure.Authentication);
		}
		catch (Exception error) when (error is DbException or DbUpdateException)
		{
			throw new AiModelProviderException(AiModelProviderFailure.ProviderError);
		}
	}

	private AiModelProviderException ProviderError(HttpResponseMessage response)
	{
		var failure = response.StatusCode switch
		{
			HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => AiModelProviderFailure.Authentication,
			HttpStatusCode.NotFound => AiModelProviderFailure.ModelNotFound,
			HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => AiModelProviderFailure.Timeout,
			HttpStatusCode.TooManyRequests => AiModelProviderFailure.RateLimit,
			_ => AiModelProviderFailure.ProviderError
		};
		var retry = response.Headers.RetryAfter;
		var wait = retry?.Delta ?? (retry?.Date - clock.GetUtcNow());
		return new AiModelProviderException(failure, failure == AiModelProviderFailure.RateLimit && wait >= TimeSpan.Zero ? wait : null);
	}
}
