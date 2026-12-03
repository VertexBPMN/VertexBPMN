using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using VertexBPMN.Sdk.AiModels;

namespace VertexBPMN.Studio.Components.Shared;

[SuppressMessage("Design", "CA1515", Justification = "The generated Razor component is public.")]
public sealed partial class AiModelConnectionEditor
{
	[Parameter] public AiModelConnectionInfo? Connection { get; set; }
	[Parameter] public bool ReplaceKeyOnly { get; set; }
	[Parameter] public EventCallback Saved { get; set; }
	[Parameter] public EventCallback Cancelled { get; set; }

	private sealed record Template(string Id, string Name, string Kind, string Protocol, string Address, string Model = "");

	// These editable addresses are the defaults offered by each product's Studio template.
	[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "S1075", Justification = "The editor offers documented provider addresses as editable defaults.")]
	private static readonly Template[] Templates =
	[
		new("ollama", "Ollama", "LocalEndpoint", "ollama", "http://127.0.0.1:11434/"),
		new("lm-studio", "LM Studio", "LocalEndpoint", "openai-chat", "http://127.0.0.1:1234/v1/"),
		new("llama-cpp", "llama.cpp-Server", "LocalEndpoint", "openai-chat", "http://127.0.0.1:8080/v1/"),
		new("openai", "OpenAI", "ApiKey", "openai-chat", "https://api.openai.com/v1/", "gpt-6.2-astra"),
		new("anthropic", "Anthropic", "ApiKey", "anthropic-messages", "https://api.anthropic.com/v1/"),
		new("compatible", "OpenAI-kompatibler Cloud-Dienst", "ApiKey", "openai-chat", string.Empty)
	];

	private Template _template = Templates[0];
	private AiModelConnectionInfo? _editing;
	private bool _initialized;
	private bool _keyOnly;
	private bool _enabled = true;
	private string _name = string.Empty;
	private string _address = string.Empty;
	private string _model = string.Empty;
	private string? _effort;
	private string? _timeout;
	private string? _rawKey;
	private string? _error;
	private int _keyInputVersion;
	[SuppressMessage("Usage", "CA2213", Justification = "SaveAsync disposes its local source after the request terminates. The component only cancels it on navigation.")]
	private CancellationTokenSource? _pending;
	private bool Saving => _pending is not null;
	private string Title => (ReplaceKeyOnly, _editing) switch
	{
		(true, _) => $"Schlüssel ersetzen · {_editing?.Name}",
		(false, null) => "Modellverbindung hinzufügen",
		_ => "Modellverbindung bearbeiten"
	};
	private string KeyHint => _editing?.HasKey == true && !ReplaceKeyOnly
		? "Schlüssel gesetzt. Bei unveränderter Basisadresse kann das Feld leer bleiben."
		: "Der Schlüssel wird im Schlüsselspeicher des Mandanten hinterlegt.";

	protected override void OnParametersSet()
	{
		if (_initialized && _editing?.Id == Connection?.Id && _keyOnly == ReplaceKeyOnly)
		{
			return;
		}
		_pending?.Cancel();
		_initialized = true;
		_editing = Connection;
		_keyOnly = ReplaceKeyOnly;
		_error = null;
		ClearKey();
		_template = _editing is null ? Templates[0] : FindTemplate(_editing);
		_name = _editing?.Name ?? _template.Name;
		_address = _editing?.BaseUrl ?? _template.Address;
		_model = _editing?.Model ?? _template.Model;
		_effort = _editing?.ReasoningEffort;
		_timeout = _editing?.TimeoutSeconds?.ToString(CultureInfo.InvariantCulture);
		_enabled = _editing?.Enabled ?? true;
	}

	private static Template FindTemplate(AiModelConnectionInfo connection)
	{
		var matches = Templates.Where(t => t.Kind == connection.Kind && t.Protocol == connection.Protocol).ToArray();
		var exact = Array.Find(matches, t => t.Address == connection.BaseUrl);
		return exact ?? Array.Find(matches, t => t.Id == "compatible") ?? matches.FirstOrDefault() ?? Templates[0];
	}

	private void ChangeTemplate(ChangeEventArgs args)
	{
		var next = Array.Find(Templates, t => t.Id == args.Value?.ToString());
		if (next is null || next == _template)
		{
			return;
		}
		if (string.IsNullOrWhiteSpace(_name) || _name == _template.Name)
		{
			_name = next.Name;
		}
		_template = next;
		_address = next.Address;
		_model = next.Model;
		_effort = IsGpt62(_model) ? "medium" : null;
		_error = null;
		ClearKey();
	}

	private void SetModel(string? input)
	{
		var value = input ?? string.Empty;
		var supportsEffort = IsGpt62(value);
		if (_template.Protocol == "openai-chat" && IsGpt62(_model) != supportsEffort)
		{
			_effort = supportsEffort ? "medium" : null;
		}
		_model = value;
	}

	private static bool IsGpt62(string model) =>
		string.Equals(model.Trim(), "gpt-6.2", StringComparison.OrdinalIgnoreCase) || model.Trim().StartsWith("gpt-6.2-", StringComparison.OrdinalIgnoreCase);

	private void ReadKey(ChangeEventArgs args) => _rawKey = args.Value?.ToString();

	private void ClearKey()
	{
		_rawKey = null;
		_keyInputVersion++;
	}

	private async Task SaveAsync()
	{
		if (Saving)
		{
			return;
		}
		var key = _rawKey?.Trim();
		const string prefix = "Bearer";
		if (key?.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) == true &&
			(key.Length == prefix.Length || char.IsWhiteSpace(key[prefix.Length])))
		{
			key = key[prefix.Length..].Trim();
		}
		key = string.IsNullOrEmpty(key) ? null : key;
		ClearKey();
		_error = Validate(key, out var seconds);
		if (_error is not null)
		{
			return;
		}
		using var pending = new CancellationTokenSource();
		_pending = pending;
		try
		{
			await SubmitAsync(key, seconds, pending.Token);
		}
		catch (OperationCanceledException) when (pending.IsCancellationRequested) { return; }
		catch (OperationCanceledException) { _error = "Das Zeitlimit beim Speichern wurde überschritten."; }
		catch (HttpRequestException error)
		{
			_error = error.StatusCode switch
			{
				HttpStatusCode.BadRequest => "Bitte Basisadresse, Zugangsart und Modell prüfen. Eine geänderte Cloud-Basisadresse erfordert einen neuen API-Schlüssel.",
				HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => "Zum Speichern ist eine Anmeldung als Administrator erforderlich.",
				HttpStatusCode.NotFound => "Die Verbindung oder die Modellverwaltung ist nicht mehr verfügbar.",
				HttpStatusCode.Conflict => "Der Name ist bereits vergeben oder die Verbindung wurde zwischenzeitlich geändert. Bei einem Versionskonflikt schließen Sie das Formular und öffnen es erneut.",
				_ => "Die Verbindung konnte nicht gespeichert werden. Bitte erneut versuchen."
			};
		}
		catch (Exception error) when (error is JsonException or InvalidOperationException)
		{
			_error = "Die Antwort der Modellverwaltung konnte nicht gelesen werden. Bitte die Liste erneut öffnen.";
		}
		finally { _pending = null; }
		if (_error is null && !pending.IsCancellationRequested)
		{
			await Saved.InvokeAsync();
		}
	}

	private string? Validate(string? key, out int? seconds)
	{
		seconds = null;
		if (key is not null && (key.Length > 16_384 || key.Any(ch => ch is < '!' or > '~')))
		{
			return "Bitte einen API-Schlüssel ohne Leerzeichen eingeben.";
		}
		if ((ReplaceKeyOnly || (_template.Kind == "ApiKey" && _editing?.HasKey != true)) && key is null)
		{
			return "Bitte einen API-Schlüssel eingeben.";
		}
		if (ReplaceKeyOnly)
		{
			return _editing?.Kind == "ApiKey" ? null : "Bitte eine Cloud-Verbindung auswählen.";
		}
		if (string.IsNullOrWhiteSpace(_name) || string.IsNullOrWhiteSpace(_model))
		{
			return "Bitte Namen und Modellkennung eingeben.";
		}
		if (!Uri.TryCreate(_address, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https") ||
			(_template.Kind == "ApiKey" && address.Scheme != "https"))
		{
			return "Bitte eine vollständige Basisadresse eingeben. Cloud-Verbindungen benötigen HTTPS.";
		}
		if (_template.Id == "openai" && IsGpt62(_model) && !string.IsNullOrWhiteSpace(_effort) &&
			_effort.Trim() is not ("low" or "medium" or "high" or "xhigh" or "max"))
		{
			return "Für den Denkaufwand low, medium, high, xhigh oder max eintragen oder das Feld leer lassen.";
		}
		if (!string.IsNullOrWhiteSpace(_timeout))
		{
			if (!int.TryParse(_timeout, NumberStyles.None, CultureInfo.InvariantCulture, out var value) || value <= 0)
			{
				return "Das Zeitlimit muss eine positive ganze Zahl sein.";
			}
			seconds = value;
		}
		return null;
	}

	private Task<AiModelConnectionInfo> SubmitAsync(string? key, int? seconds, CancellationToken token)
	{
		if (ReplaceKeyOnly)
		{
			return Client.ReplaceAiModelKeyAsync(_editing!.Id, new(key!, _editing.Version), token);
		}
		var request = new AiModelConnectionWrite(_name.Trim(), _template.Kind, _template.Protocol, _address.Trim(), _model.Trim(),
			_effort?.Trim(), seconds, _enabled, key, _editing?.Version);
		return _editing is null ? Client.CreateAiModelConnectionAsync(request, token) : Client.UpdateAiModelConnectionAsync(_editing.Id, request, token);
	}

	private Task CancelAsync()
	{
		ClearKey();
		_pending?.Cancel();
		return Cancelled.InvokeAsync();
	}

	public void Dispose()
	{
		ClearKey();
		_pending?.Cancel();
	}
}
