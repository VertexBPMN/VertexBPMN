using System.Globalization;
using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using MudBlazor;
using VertexBPMN.Sdk.AiModels;

namespace VertexBPMN.Studio.Components.Shared;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1515", Justification = "Razor generates a public component class.")]
public sealed partial class AiModelRegistryPanel
{
	[CascadingParameter] private Task<AuthenticationState> Authentication { get; set; } = null!;

	private readonly CancellationTokenSource _lifetime = new();
	private readonly Dictionary<string, (long Version, Guid? Target)> _selections = new(StringComparer.Ordinal);
	private IReadOnlyList<AiModelConnectionInfo> _connections = [];
	private IReadOnlyList<AiModelBindingInfo> _bindings = [];
	private AiModelSettings? _settings;
	private AiModelConnectionInfo? _editConnection;
	private (AiModelBindingInfo Binding, AiModelConnectionInfo Connection)? _consent;
	private MudButton? _cancelConsent;
	private bool _focusConsent;
	private bool _visible;
	private bool _admin;
	private bool _busy;
	private bool _editing;
	private bool _replaceKey;
	private int _revision;
	private string? _error;
	private string? _notice;
	private string? _tenant;

	private bool ControlsLocked => _busy || _editing || _consent.HasValue || !RendererInfo.IsInteractive;

	protected override async Task OnInitializedAsync()
	{
		var user = (await Authentication).User;
		_tenant = user.FindFirst("tenant_id")?.Value;
		_admin = user.IsInRole("Admin");
		if (_admin || user.IsInRole("ProcessManager"))
		{
			await RunAsync(async token =>
			{
				var flags = await Flags.GetAllAsync(token);
				_visible = flags.TryGetProperty("ai-models", out var flag) && flag.ValueKind == JsonValueKind.True;
				if (_visible)
				{
					await LoadAsync(token);
				}
			});
		}
	}

	protected override async Task OnAfterRenderAsync(bool firstRender)
	{
		if (_focusConsent && _cancelConsent is not null)
		{
			_focusConsent = false;
			await _cancelConsent.FocusAsync();
		}
	}

	private async Task LoadAsync(CancellationToken token)
	{
		var connections = await Client.ListAiModelConnectionsAsync(token);
		var bindings = await Client.ListAiModelBindingsAsync(token);
		var settings = await Client.GetAiModelSettingsAsync(token);
		(_connections, _bindings, _settings) = (connections, bindings, settings);
		_revision++;
	}

	private Task RefreshAsync() => RunAsync(LoadAsync);

	private void OpenEditor(AiModelConnectionInfo? entry)
	{
		_error = _notice = null;
		_editConnection = entry;
		_replaceKey = false;
		_editing = true;
	}

	private void OpenKeyEditor(AiModelConnectionInfo entry)
	{
		OpenEditor(entry);
		_replaceKey = true;
	}

	private Task CloseEditorAsync()
	{
		_editing = false;
		_editConnection = null;
		return RefreshAsync();
	}

	private Task TestAsync(AiModelConnectionInfo entry) => ChangeAsync(async token =>
	{
		var result = await Client.TestAiModelConnectionAsync(entry.Id, token);
		_notice = $"{entry.Name} · {TestLabel(result.Status)} ({result.LatencyMs} ms)";
	});

	private Task ToggleAsync(AiModelConnectionInfo entry) => ChangeAsync(token => Client.UpdateAiModelConnectionAsync(entry.Id,
		new(entry.Name, entry.Kind, entry.Protocol, entry.BaseUrl, entry.Model, entry.ReasoningEffort, entry.TimeoutSeconds,
			!entry.Enabled, ExpectedVersion: entry.Version), token));

	private Task DeleteAsync(AiModelConnectionInfo entry) =>
		ChangeAsync(token => Client.DeleteAiModelConnectionAsync(entry.Id, entry.Version, token));

	private Task SetLocalOnlyAsync(ChangeEventArgs args) =>
		ChangeAsync(token => Client.SetAiModelSettingsAsync(new(args.Value is true, _settings!.Version), token));

	private Guid? SelectedConnection(AiModelBindingInfo binding)
	{
		if (_selections.TryGetValue(binding.FeatureKey, out var selection) && selection.Version == binding.Version &&
			(selection.Target is null || _connections.Any(c => c.Id == selection.Target && c.Enabled && !CloudLocked(c))))
		{
			return selection.Target;
		}
		return binding.ConnectionId;
	}

	private void SelectConnection(AiModelBindingInfo binding, ChangeEventArgs args)
	{
		_selections[binding.FeatureKey] = (binding.Version, Guid.TryParse(args.Value as string, out var id) ? id : null);
	}

	private Task ApplySelectionAsync(AiModelBindingInfo binding)
	{
		var selected = SelectedConnection(binding);
		_selections.Remove(binding.FeatureKey);
		_revision++;
		if (selected is not { } id)
		{
			return binding.ConnectionId is null ? Task.CompletedTask :
				ChangeAsync(token => Client.RemoveAiModelBindingAsync(binding.FeatureKey, binding.Version, token));
		}
		var target = _connections.Single(c => c.Id == id);
		if (IsCloud(target))
		{
			AskConsent(binding, target);
			return Task.CompletedTask;
		}
		return SaveBindingAsync(binding, target, null);
	}

	private void AskConsent(AiModelBindingInfo binding, AiModelConnectionInfo target)
	{
		_error = _notice = null;
		_consent = (binding, target);
		_focusConsent = true;
	}

	private void CancelConsent()
	{
		_consent = null;
		_revision++;
	}

	private void ConsentKeyDown(KeyboardEventArgs args)
	{
		if (args.Key == "Escape")
		{
			CancelConsent();
		}
	}

	private Task ConfirmConsentAsync()
	{
		var (binding, target) = _consent!.Value;
		CancelConsent();
		return SaveBindingAsync(binding, target, target.Version);
	}

	private Task SaveBindingAsync(AiModelBindingInfo binding, AiModelConnectionInfo target, long? consentedVersion) =>
		ChangeAsync(token => Client.SetAiModelBindingAsync(binding.FeatureKey, new(target.Id, binding.Version, consentedVersion), token));

	private Task RevokeAsync(AiModelBindingInfo binding) =>
		ChangeAsync(token => Client.RevokeAiModelConsentAsync(binding.FeatureKey, binding.Version, token));

	private Task ChangeAsync(Func<CancellationToken, Task> action) => RunAsync(async token =>
	{
		await action(token);
		await LoadAsync(token);
	});

	private async Task RunAsync(Func<CancellationToken, Task> action)
	{
		if (_busy || _lifetime.IsCancellationRequested)
		{
			return;
		}
		_busy = true;
		_error = _notice = null;
		try
		{
			await action(_lifetime.Token);
		}
		catch (HttpRequestException ex)
		{
			_error = ex.StatusCode switch
			{
				HttpStatusCode.Conflict => "Die Änderung ist nicht möglich. Prüfen Sie den aktuellen Stand und bestehende Modellzuordnungen.",
				HttpStatusCode.TooManyRequests => "Höchstens zehn Verbindungstests pro Minute sind möglich.",
				HttpStatusCode.Forbidden => "Für diese Aktion fehlt die Berechtigung.",
				_ => "Die Modellverwaltung konnte die Anfrage nicht ausführen."
			};
		}
		catch (OperationCanceledException)
		{
			if (!_lifetime.IsCancellationRequested)
			{
				_error = "Das Zeitlimit der Modellverwaltung wurde überschritten.";
			}
		}
		catch (Exception error) when (error is JsonException or InvalidOperationException)
		{
			_error = "Die Modellverwaltung hat eine ungültige Antwort geliefert.";
		}
		finally
		{
			_busy = false;
			_revision++;
		}
	}

	private static bool IsCloud(AiModelConnectionInfo entry) => entry.Kind == "ApiKey";
	private bool CloudLocked(AiModelConnectionInfo entry) => _settings?.LocalOnly == true && IsCloud(entry);

	private string OptionLabel(AiModelConnectionInfo entry)
	{
		if (CloudLocked(entry))
		{
			return entry.Name + " (Cloud gesperrt)";
		}
		return entry.Enabled ? entry.Name : entry.Name + " (aus)";
	}

	private static string FeatureLabel(string key) => key switch
	{
		"modeling.generate" => "Prozessentwurf erzeugen",
		"modeling.change" => "Prozessmodell ändern",
		_ => "Chat-Zuordnung (reserviert)"
	};

	private static string TestLabel(string? status) => status switch
	{
		null => "Noch nicht getestet",
		"Success" => "Erfolgreich",
		"Authentication" => "Zugangsdaten abgewiesen",
		"Network" => "Anbieter nicht erreichbar",
		"Timeout" => "Zeitlimit überschritten",
		"ModelNotFound" => "Modell nicht gefunden",
		"RateLimit" => "Aufruflimit erreicht",
		"InvalidResponse" => "Ungültige Modellantwort",
		"ResponseTooLarge" => "Modellantwort zu groß",
		_ => "Anbieterfehler"
	};

	private static string Timestamp(DateTime date) => DateTime.SpecifyKind(date, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);
	private static string DisplayTime(DateTime date) => date.ToString("dd.MM.yyyy HH:mm 'UTC'", CultureInfo.InvariantCulture);

	public void Dispose()
	{
		_lifetime.Cancel();
		_lifetime.Dispose();
		GC.SuppressFinalize(this);
	}
}
