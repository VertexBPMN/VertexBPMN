using System.Text.Json;
using System.Diagnostics.Metrics;
using System.Xml;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Entities.Debugging;
using VertexBPMN.Domain.Interfaces;
using VertexBPMN.Infrastructure.Persistence;

namespace VertexBPMN.Api.Debug;
/// <summary>
/// Moves a persisted execution token through exactly one BPMN sequence-flow step.
/// </summary>
internal sealed class PersistentVisualDebugStepService(BpmnDbContext db, IBpmnParser bpmnParser, ILogger<PersistentVisualDebugStepService> logger) : IVisualDebugStepService
{
	private static readonly Lock RegistryLock = new();
	private static readonly Dictionary<Guid, InstanceLock> InstanceLocks = [];
	private static readonly Meter DebugMeter = new("VertexBPMN.VisualDebugger");

	static PersistentVisualDebugStepService()
	{
		DebugMeter.CreateObservableGauge("vertexbpmn.debug.instance_locks", () =>
		{
			lock (RegistryLock)
			{
				return InstanceLocks.Count;
			}
		});
	}

	public async Task<VisualDebugStepResult> StepAsync(Guid processInstanceId, CancellationToken cancellationToken = default)
	{
		var entry = RegisterInstanceLock(processInstanceId);
		var acquired = false;
		try
		{
			await entry.Gate.WaitAsync(cancellationToken);
			acquired = true;
			return await StepLockedInstanceAsync(processInstanceId, cancellationToken);
		}
		finally
		{
			if (acquired)
			{
				entry.Gate.Release();
			}
			UnregisterInstanceLock(processInstanceId, entry);
		}
	}

	private async Task<VisualDebugStepResult> StepLockedInstanceAsync(Guid processInstanceId, CancellationToken cancellationToken)
	{
		var instance = await db.ProcessInstances.SingleOrDefaultAsync(value => value.Id == processInstanceId, cancellationToken) ?? throw new KeyNotFoundException($"Process instance '{processInstanceId}' was not found.");
		if (instance.Status is ProcessInstanceStatus.Completed or ProcessInstanceStatus.Terminated)
		{
			throw new InvalidOperationException($"Process instance '{processInstanceId}' is already completed.");
		}

		var definition = await db.ProcessDefinitions.SingleOrDefaultAsync(value => value.Id == instance.ProcessDefinitionId, cancellationToken) ?? throw new KeyNotFoundException($"Process definition '{instance.ProcessDefinitionId}' was not found.");
		if (string.IsNullOrWhiteSpace(definition.BpmnXml))
		{
			throw new InvalidOperationException("The process definition has no BPMN XML for visual stepping.");
		}

		var model = await bpmnParser.ParseAsync(definition.BpmnXml, cancellationToken);
		var tokens = await db.ExecutionTokens.Where(value => value.ProcessInstanceId == processInstanceId).OrderBy(value => value.CreatedAt).ToListAsync(cancellationToken);
		var token = GetOrCreateActiveToken(processInstanceId, model, tokens);

		var startActivityId = token.CurrentNodeId;
		var nextFlow = (model.SequenceFlows ?? []).Where(value => value.SourceRef == startActivityId).OrderByDescending(value => value.IsDefault).ThenByDescending(value => value.Priority ?? int.MinValue).ThenBy(value => value.Id, StringComparer.Ordinal).FirstOrDefault() ?? throw new InvalidOperationException($"Activity '{startActivityId}' has no outgoing sequence flow for visual stepping.");
		var endActivityId = nextFlow.TargetRef;
		var endNodeType = GetNodeType(model, endActivityId, definition.BpmnXml);
		var timestamp = DateTime.UtcNow;
		var processCompleted = string.Equals(endNodeType, "endEvent", StringComparison.OrdinalIgnoreCase);
		token.CurrentNodeId = endActivityId;
		token.NodeType = endNodeType;
		token.State = processCompleted ? "Completed" : "Active";
		var activeTokenIds = tokens.Where(value => !string.Equals(value.State, "Completed", StringComparison.OrdinalIgnoreCase)).Select(value => value.Id == token.Id ? endActivityId : value.CurrentNodeId).ToList();
		instance.ActiveTokens = activeTokenIds;
		instance.ActiveTasks = processCompleted || !IsTaskNode(endNodeType) ? [] : [endActivityId];
		instance.State = processCompleted ? "Completed" : endActivityId;
		instance.Status = processCompleted ? ProcessInstanceStatus.Completed : ProcessInstanceStatus.Running;
		instance.EndedAt = processCompleted ? timestamp : null;
		instance.LastModified = timestamp;
		db.HistoryEvents.Add(new HistoryEvent { Id = Guid.NewGuid(), ProcessInstanceId = processInstanceId, EventType = "VISUAL_DEBUG_STEP_OVER", Timestamp = timestamp, Details = "Persisted visual-debug step-over", ElementId = endActivityId, TenantId = instance.TenantId, Data = JsonSerializer.Serialize(new { startActivityId, endActivityId, endNodeType, processCompleted }) });
		await db.SaveChangesAsync(cancellationToken);
		if (logger.IsEnabled(Microsoft.Extensions.Logging.LogLevel.Information))
		{
			logger.LogInformation("Persisted visual-debug step-over for process {ProcessInstanceId}: {StartActivityId} -> {EndActivityId}", processInstanceId, startActivityId, endActivityId);
		}
		return new VisualDebugStepResult
		{
			ProcessInstanceId = processInstanceId,
			TokenId = token.Id,
			StartActivityId = startActivityId,
			EndActivityId = endActivityId,
			EndNodeType = endNodeType,
			ProcessCompleted = processCompleted,
			Timestamp = timestamp,
			Instance = instance
		};
	}

	internal static bool HasInstanceLock(Guid processInstanceId)
	{
		lock (RegistryLock)
		{
			return InstanceLocks.ContainsKey(processInstanceId);
		}
	}

	private static InstanceLock RegisterInstanceLock(Guid processInstanceId)
	{
		lock (RegistryLock)
		{
			if (!InstanceLocks.TryGetValue(processInstanceId, out var entry))
			{
				entry = new InstanceLock();
				InstanceLocks.Add(processInstanceId, entry);
			}
			// Each caller pins the same gate before it waits, including callers that may cancel.
			entry.Participants++;
			return entry;
		}
	}

	private static void UnregisterInstanceLock(Guid processInstanceId, InstanceLock entry)
	{
		lock (RegistryLock)
		{
			if (--entry.Participants == 0)
			{
				InstanceLocks.Remove(processInstanceId);
				entry.Dispose();
			}
		}
	}

	private sealed class InstanceLock : IDisposable
	{
		internal SemaphoreSlim Gate { get; } = new(1, 1);
		internal int Participants { get; set; }
		public void Dispose() => Gate.Dispose();
	}

	private ExecutionToken GetOrCreateActiveToken(Guid processInstanceId, VertexBPMN.Domain.Model.Bpmn.BpmnModel model, List<ExecutionToken> tokens)
	{
		var token = tokens.FirstOrDefault(value => !string.Equals(value.State, "Completed", StringComparison.OrdinalIgnoreCase));
		if (token is not null)
		{
			return token;
		}

		var startEvent = model.Events?.FirstOrDefault(value => value.Type == "startEvent") ?? throw new InvalidOperationException("The process definition has no start event.");
		token = new ExecutionToken
		{
			Id = Guid.NewGuid(),
			ProcessInstanceId = processInstanceId,
			CurrentNodeId = startEvent.Id,
			NodeType = startEvent.Type,
			CreatedAt = DateTime.UtcNow,
			State = "Active"
		};
		db.ExecutionTokens.Add(token);
		tokens.Add(token);
		return token;
	}

	private static string GetNodeType(VertexBPMN.Domain.Model.Bpmn.BpmnModel model, string activityId, string bpmnXml)
	{
		var modelType = model.Events?.FirstOrDefault(value => value.Id == activityId)?.Type ?? model.Tasks?.FirstOrDefault(value => value.Id == activityId)?.Type ?? model.Gateways?.FirstOrDefault(value => value.Id == activityId)?.Type ?? (model.Subprocesses?.Any(value => value.Id == activityId) == true ? "subProcess" : null);
		if (!string.IsNullOrWhiteSpace(modelType))
		{
			return modelType;
		}

		try
		{
			var element = XDocument.Parse(bpmnXml, LoadOptions.PreserveWhitespace).Descendants().FirstOrDefault(value => string.Equals(value.Attribute("id")?.Value, activityId, StringComparison.Ordinal));
			return element?.Name.LocalName ?? "unknown";
		}
		catch (XmlException)
		{
			return "unknown";
		}
	}

	private static bool IsTaskNode(string nodeType) => nodeType.EndsWith("Task", StringComparison.OrdinalIgnoreCase) || string.Equals(nodeType, "subProcess", StringComparison.OrdinalIgnoreCase);
}
