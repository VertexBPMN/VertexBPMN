using System.Xml;
using System.Xml.Linq;
using VertexBPMN.Domain.Model.Bpmn;

namespace VertexBPMN.Engine.Parsing;

/// <summary>Resolves top-level callable elements in one parsed BPMN definitions document.</summary>
internal sealed class BpmnCallableDocument
{
	private readonly BpmnModel _model;
	private readonly Dictionary<string, BpmnCallableElement> _declarations;
	private readonly Dictionary<string, BpmnModel> _processes = new(StringComparer.Ordinal);

	internal BpmnCallableDocument(BpmnModel model)
	{
		_model = model;
		try
		{
			_declarations = (model.CallableElements ?? []).ToDictionary(element => element.Id, StringComparer.Ordinal);
		}
		catch (ArgumentException error)
		{
			throw new InvalidOperationException("Duplicate callable element ID in the BPMN definitions.", error);
		}
	}

	internal static bool IsCallableType(string type) => type is "process" or "globalTask" or "globalUserTask";

	internal static string? GetPrefixNamespace(string? reference, Func<string, string?> lookupNamespace)
	{
		var value = reference?.Trim();
		var colon = value?.IndexOf(':', StringComparison.Ordinal) ?? -1;
		return colon > 0 ? lookupNamespace(value![..colon]) : null;
	}

	internal XName GetReference(BpmnTask call)
	{
		var value = call.Attributes?.GetValueOrDefault("calledElement")?.Trim();
		if (string.IsNullOrEmpty(value))
		{
			throw new InvalidOperationException($"Call activity '{call.Id}' is missing its calledElement.");
		}

		try
		{
			var colon = value.IndexOf(':', StringComparison.Ordinal);
			if (colon < 0)
			{
				return XName.Get(XmlConvert.VerifyNCName(value));
			}
			if (colon == 0 || colon == value.Length - 1)
			{
				throw new InvalidOperationException($"Invalid calledElement QName '{value}' on call activity '{call.Id}'.");
			}

			var prefix = XmlConvert.VerifyNCName(value[..colon]);
			var localName = XmlConvert.VerifyNCName(value[(colon + 1)..]);
			if (string.IsNullOrEmpty(call.CalledElementNamespace))
			{
				throw new InvalidOperationException($"Unbound calledElement prefix '{prefix}' on call activity '{call.Id}' in '{_model.ProcessId}'.");
			}
			return XName.Get(localName, call.CalledElementNamespace);
		}
		catch (XmlException error)
		{
			throw new InvalidOperationException($"Invalid calledElement QName '{value}' on call activity '{call.Id}'.", error);
		}
	}

	internal bool MatchesNamespace(XName name)
		=> name.Namespace == XNamespace.None || name.NamespaceName.Equals(_model.TargetNamespace, StringComparison.Ordinal);

	internal BpmnModel SelectProcess(string processId)
	{
		if (_processes.TryGetValue(processId, out var process))
		{
			return process;
		}
		if (_model.CallableElements == null && processId == _model.ProcessId && processId.Length > 0)
		{
			// A programmatically constructed single-process model has no XML declarations.
			return _model;
		}
		if (!_declarations.TryGetValue(processId, out var declaration) || declaration.Type != "process")
		{
			throw new InvalidOperationException($"Process '{processId}' was not declared in the BPMN definitions.");
		}

		var tasks = _model.Tasks?.Where(t => t.ProcessId == processId).ToArray() ?? [];
		var subprocesses = _model.Subprocesses?.Where(s => s.ProcessId == processId).ToArray() ?? [];
		process = _model with
		{
			ProcessId = processId,
			Name = declaration.Name ?? string.Empty,
			Tasks = tasks,
			Events = _model.Events?.Where(e => e.ProcessId == processId).ToArray(),
			Gateways = _model.Gateways?.Where(g => g.ProcessId == processId).ToArray(),
			SequenceFlows = _model.SequenceFlows?.Where(f => f.ProcessId == processId).ToArray(),
			Subprocesses = subprocesses,
			Activities = tasks.Cast<object>().Concat(subprocesses),
			Runtime = null
		};
		_processes.Add(processId, process);
		return process;
	}

	internal bool TryResolve(XName name, out BpmnModel? process, out BpmnTask? globalTask)
	{
		process = null;
		globalTask = null;
		if (!MatchesNamespace(name))
		{
			return false;
		}
		if (!_declarations.TryGetValue(name.LocalName, out var declaration))
		{
			if (_model.CallableElements == null && name.LocalName == _model.ProcessId)
			{
				process = _model;
				return true;
			}
			return false;
		}
		if (declaration.Type == "process")
		{
			process = SelectProcess(declaration.Id);
		}
		else
		{
			globalTask = declaration.GlobalTask;
		}
		return true;
	}
}
