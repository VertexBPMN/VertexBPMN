using Microsoft.Extensions.Logging;
using VertexBPMN.Domain.Entities;
using VertexBPMN.Domain.Exceptions;
using VertexBPMN.Domain.Model.Bpmn;
using VertexBPMN.Engine.Parsing;

namespace VertexBPMN.Engine.Execution;

public partial class DistributedProcessEngine
{
	private sealed record CallTarget(CallableProcess? Process, BpmnTask? GlobalTask);

	private sealed record DefinitionSource(BpmnCallableDocument Document, string Key, string? Xml);

	private sealed class CallableProcess(DefinitionSource source, BpmnModel model)
	{
		public DefinitionSource Source { get; } = source;
		public BpmnModel Model { get; } = model;
		public Dictionary<string, CallTarget> Calls { get; } = new(StringComparer.Ordinal);
	}

	private async Task<CallableProcess> ResolveCallsAsync(DefinitionSource rootSource, CancellationToken cancellationToken)
	{
		const int maxModels = 64;
		var documents = new Dictionary<string, DefinitionSource>(StringComparer.Ordinal) { [rootSource.Key] = rootSource };
		var root = new CallableProcess(rootSource, rootSource.Document.SelectProcess(rootSource.Key));
		var processes = new Dictionary<BpmnModel, CallableProcess>(ReferenceEqualityComparer.Instance) { [root.Model] = root };
		var pending = new Stack<CallableProcess>();
		pending.Push(root);
		while (pending.TryPop(out var caller))
		{
			cancellationToken.ThrowIfCancellationRequested();
			ExternalTaskValidation.RejectUnsupported(caller.Model);
			foreach (var call in (caller.Model.Tasks ?? []).Where(task => task.Type == "callActivity"))
			{
				var source = caller.Source;
				var name = source.Document.GetReference(call);
				if (!source.Document.TryResolve(name, out var model, out var globalTask))
				{
					var deploymentKey = name.LocalName;
					if (!documents.TryGetValue(deploymentKey, out source))
					{
						var xml = await _store.GetBpmnModelAsync(deploymentKey);
						source = new DefinitionSource(new BpmnCallableDocument(await _bpmnParser.ParseAsync(xml, cancellationToken)), deploymentKey, xml);
						documents.Add(deploymentKey, source);
					}
					if (!source.Document.TryResolve(name, out model, out globalTask))
					{
						throw new KeyNotFoundException($"Callable element '{name}' was not found in the deployed BPMN document '{deploymentKey}'.");
					}
				}

				CallableProcess? child = null;
				if (model is not null && !processes.TryGetValue(model, out child))
				{
					if (processes.Count >= maxModels)
					{
						throw new InvalidOperationException("external_task_call_graph_limit");
					}
					child = new CallableProcess(source, model);
					processes.Add(model, child);
					pending.Push(child);
				}
				caller.Calls.Add(call.Id, new(child, globalTask));
			}
		}
		return root;
	}

	private sealed class CallFrame(DistributedRun run, CallableProcess definition, CallFrame? parent, ExecutionToken? caller, Dictionary<string, object> variables)
	{
		public DistributedRun Run { get; } = run;
		public CallableProcess Definition { get; } = definition;
		public CallFrame? Parent { get; } = parent;
		public ExecutionToken? Caller { get; } = caller;
		public BpmnModel Model { get; } = definition.Model with { ProcessVariables = variables };
		public ProcessInstance Instance { get; } = new()
		{
			Id = Guid.NewGuid(),
			ProcessId = definition.Model.ProcessId,
			ParentProcessInstanceId = parent?.Instance.Id,
			CallingActivityId = caller?.CurrentNodeId,
			StartedAt = DateTime.UtcNow,
			State = ExecutionToken.PendingState,
			Variables = variables
		};
		public int Depth { get; } = (parent?.Depth ?? 0) + 1;

		private readonly HashSet<MessageResumeClaim> _subscriptions = [];
		public void TrackSubscription(MessageResumeClaim claim)
		{
			lock (_subscriptions)
			{
				_subscriptions.Add(claim);
			}
		}

		public void ForgetSubscription(MessageResumeClaim claim)
		{
			lock (_subscriptions)
			{
				_subscriptions.Remove(claim);
			}
		}

		public void StopSubscriptions()
		{
			MessageResumeClaim[] subscriptions;
			lock (_subscriptions)
			{
				subscriptions = [.. _subscriptions];
			}
			foreach (var claim in subscriptions)
			{
				claim.Detach();
			}
		}

		public bool HasTerminatedParent => Parent is not null &&
			(Parent.Instance.Status == ProcessInstanceStatus.Terminated || Parent.HasTerminatedParent);
	}

	private sealed class DistributedRun(DistributedProcessEngine engine)
	{
		private readonly Lock _gate = new();
		private Task _previousTurn = Task.CompletedTask;
		private readonly AsyncLocal<InlineDispatch?> _activeDispatch = new();
		public bool Aborted { get; private set; }
		public List<CallFrame> Frames { get; } = [];
		public List<string> Trace { get; } = [];

		public async Task ScheduleAsync(Func<Task> action, CancellationToken cancellationToken)
		{
			// Subscribers may call back synchronously from the dispatcher that is processing this run.
			if (_activeDispatch.Value?.TryDefer(action) == true)
			{
				return;
			}
			var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
			Task previous;
			lock (_gate)
			{
				previous = _previousTurn;
				_previousTurn = completed.Task;
			}
			await previous;
			var dispatch = new InlineDispatch();
			_activeDispatch.Value = dispatch;
			try
			{
				if (Aborted)
				{
					throw new InvalidOperationException("The distributed process run has terminated.");
				}
				cancellationToken.ThrowIfCancellationRequested();
				List<Exception>? failures = null;
				Func<Task>? next = action;
				do
				{
					try
					{
						if (!Aborted)
						{
							await next();
							await AdvanceOrAbortAsync(cancellationToken);
						}
					}
					catch (Exception error)
					{
						(failures ??= []).Add(error);
					}
				} while (dispatch.TryTake(out next));
				if (failures is [var failure])
				{
					System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
				}
				if (failures is not null)
				{
					throw new AggregateException(failures);
				}
			}
			finally
			{
				_activeDispatch.Value = null;
				completed.SetResult();
			}
		}
		private async Task AdvanceOrAbortAsync(CancellationToken cancellationToken)
		{
			try
			{
				await engine.AdvanceCallsAsync(this, cancellationToken);
			}
			catch
			{
				Aborted = true;
				var frames = Frames.ToArray();
				Frames.Clear();
				foreach (var frame in frames)
				{
					frame.StopSubscriptions();
				}
				foreach (var frame in frames)
				{
					await engine.MarkAbortedFrameAsync(frame);
				}
				throw;
			}
		}

	}

	private sealed class InlineDispatch
	{
		private readonly Queue<Func<Task>> _callbacks = new();
		private bool _closed;

		public bool TryDefer(Func<Task> action)
		{
			lock (_callbacks)
			{
				if (_closed)
				{
					return false;
				}
				_callbacks.Enqueue(action);
				return true;
			}
		}

		public bool TryTake([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Func<Task>? action)
		{
			lock (_callbacks)
			{
				if (_callbacks.TryDequeue(out action))
				{
					return true;
				}
				_closed = true;
				return false;
			}
		}
	}

	private async Task<List<string>> ExecuteDocumentAsync(BpmnModel model, string processKey, string? xml, CancellationToken cancellationToken)
	{
		var root = await ResolveCallsAsync(new(new BpmnCallableDocument(model), processKey, xml), cancellationToken);
		var run = new DistributedRun(this);
		var frame = new CallFrame(run, root, null, null, CopyVariables(root.Model.ProcessVariables));
		try
		{
			await run.ScheduleAsync(() => StartFrameAsync(frame, cancellationToken), cancellationToken);
			return run.Trace;
		}
		catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
		{
			throw;
		}
		catch (Exception ex)
		{
			_logger.LogError(ex, "Failed to execute process {ProcessId}", processKey);
			throw new DistributedTokenException($"Failed to execute process {processKey}", ex);
		}
	}

	private static Dictionary<string, object> CopyVariables(Dictionary<string, object>? variables) =>
		variables is null ? new(StringComparer.Ordinal) : new(variables, StringComparer.Ordinal);

	private static BpmnEvent FindStartEvent(BpmnModel model) =>
		(model.Events ?? []).FirstOrDefault(evt => evt.Type == "startEvent" && evt.SubprocessId is null)
		?? throw new BpmnEngineException($"No startEvent found in process '{model.ProcessId}'.");

	private async Task StartFrameAsync(CallFrame frame, CancellationToken cancellationToken)
	{
		var start = FindStartEvent(frame.Model);
		frame.Instance.InstanceId = frame.Instance.Id.ToString();
		await _store.StartProcessInstanceAsync(frame.Instance, frame.Definition.Source.Key, frame.Definition.Source.Xml, cancellationToken);
		try
		{
			frame.Run.Trace.Add($"DistributedExecution: Starting process: {frame.Instance.Id}, StartEvent: {start.Id}");
			foreach (var targetId in _executionComponent.GetOutgoingFlows(frame.Model, start.Id).Select(flow => flow.TargetRef))
			{
				var token = new ExecutionToken(Guid.NewGuid(), frame.Instance.Id, targetId,
					GetNodeType(frame.Model, targetId), CopyVariables(frame.Instance.Variables), DateTime.UtcNow);
				await DistributeTokenAsync(token, cancellationToken);
				frame.Run.Trace.Add($"Start->Token:{targetId}");
			}
			frame.Run.Frames.Add(frame);
		}
		catch
		{
			frame.Instance.Status = ProcessInstanceStatus.Terminated;
			frame.Instance.State = ExecutionToken.FailedState;
			frame.Instance.EndedAt = DateTime.UtcNow;
			await _store.SaveInstanceAsync(frame.Instance);
			foreach (var token in await _store.GetTokensForInstanceAsync(frame.Instance.Id, CancellationToken.None))
			{
				token.SetState(ExecutionToken.FailedState);
				await _store.SaveTokenAsync(token);
			}
			throw;
		}
	}

	private Task ProcessCalledServiceAsync(BpmnTask task, ExecutionToken token, CallFrame frame, CancellationToken cancellationToken)
	{
		if (task.Attributes?.GetValueOrDefault("camunda:async") == "true" || task.Attributes?.GetValueOrDefault("flowable:async") == "true")
		{
			return ProcessTaskAsync(task, token, frame.Model, frame.Run.Trace, cancellationToken);
		}
		frame.Run.Trace.Add($"DistributedTask: {task.Type} {task.Id} on worker {token.AssignedWorker}");
		return ExecuteDistributedServiceTaskAsync(task, token, frame.Model, frame.Run.Trace, cancellationToken, frame);
	}

	private async Task EnterCallAsync(BpmnTask call, ExecutionToken token, CallFrame caller, CancellationToken cancellationToken)
	{
		var target = caller.Definition.Calls[call.Id];
		if (target.GlobalTask is { } global)
		{
			caller.Run.Trace.Add($"GlobalTask: {global.Type} {global.Id}");
			if (global.Type == "userTask")
			{
				if (string.IsNullOrWhiteSpace(GetUserTaskAssignee(global)))
				{
					token.SetState(ExecutionToken.WaitingState);
					await _store.SaveTokenAsync(token);
					await _messageDispatcher.QueueTaskAsync(global.Id, global.Type, token.Variables, cancellationToken);
					caller.Run.Trace.Add($"UserTask: {global.Id} queued without an assignee");
					return;
				}
				await DispatchDistributedUserTaskAsync(global, token, caller.Run.Trace, cancellationToken);
			}
			else
			{
				await ContinueToNextNodeAsync(call.Id, token, caller.Model, caller.Run.Trace, cancellationToken);
			}
			return;
		}

		const int maxCallDepth = 64;
		if (caller.Depth >= maxCallDepth)
		{
			throw new DistributedTokenException($"Call activity '{call.Id}' exceeded the maximum call depth of {maxCallDepth}.");
		}
		var child = target.Process!;
		FindStartEvent(child.Model);
		var variables = CopyVariables(child.Model.ProcessVariables);
		foreach (var pair in token.Variables)
		{
			variables[pair.Key] = pair.Value;
		}
		var frame = new CallFrame(caller.Run, child, caller, token, variables);
		token.SetState(ExecutionToken.WaitingState);
		await _store.SaveTokenAsync(token);
		caller.Run.Trace.Add($"CallActivityStarted: {call.Id} -> {child.Model.ProcessId} ({frame.Instance.Id})");
		try
		{
			await StartFrameAsync(frame, cancellationToken);
		}
		catch (Exception error) when (error is not OperationCanceledException)
		{
			// The store or dispatcher may already have accepted part of the start. Retrying would create another child.
			throw new DistributedTokenException($"Failed to start child process '{child.Model.ProcessId}' at '{call.Id}'.", error);
		}
	}

	private async Task AdvanceCallsAsync(DistributedRun run, CancellationToken cancellationToken)
	{
		const int maxDispatches = 10000;
		var dispatches = 0;
		bool progressed;
		do
		{
			cancellationToken.ThrowIfCancellationRequested();
			progressed = false;
			for (var i = run.Frames.Count - 1; i >= 0; i--)
			{
				var frame = run.Frames[i];
				var tokens = await _store.GetTokensForInstanceAsync(frame.Instance.Id, cancellationToken);
				var failed = frame.HasTerminatedParent || tokens.Any(token => token.State == ExecutionToken.FailedState);
				if (failed || tokens.All(token => token.State == ExecutionToken.CompletedState))
				{
					run.Frames.RemoveAt(i);
					await FinishFrameAsync(frame, failed, tokens, cancellationToken);
					progressed = true;
					continue;
				}
				foreach (var token in tokens.Where(token => token.State == ExecutionToken.PendingState))
				{
					if (++dispatches > maxDispatches)
					{
						throw new DistributedTokenException($"Process execution exceeded {maxDispatches} token dispatches without reaching a wait state.");
					}
					await ProcessTokenAsync(token, frame.Model, run.Trace, frame, cancellationToken);
					progressed = true;
				}
			}
		}
		while (progressed);
	}

	private async Task MarkAbortedFrameAsync(CallFrame frame)
	{
		try
		{
			var tokens = await _store.GetTokensForInstanceAsync(frame.Instance.Id, CancellationToken.None);
			await FinishFrameAsync(frame, true, tokens, CancellationToken.None);
		}
		catch (Exception error)
		{
			_logger.LogError(error, "Could not persist the failed state of aborted process instance {ProcessInstanceId}.", frame.Instance.Id);
		}
	}

	private async Task FinishFrameAsync(CallFrame frame, bool failed, IReadOnlyList<ExecutionToken> tokens, CancellationToken cancellationToken)
	{
		frame.StopSubscriptions();
		if (failed)
		{
			foreach (var token in tokens.Where(token => !IsTerminalExecutionToken(token)))
			{
				token.SetState(ExecutionToken.FailedState);
				await _store.SaveTokenAsync(token);
			}
		}
		frame.Instance.State = failed ? ExecutionToken.FailedState : ExecutionToken.CompletedState;
		frame.Instance.Status = failed ? ProcessInstanceStatus.Terminated : ProcessInstanceStatus.Completed;
		frame.Instance.EndedAt = DateTime.UtcNow;
		await _store.SaveInstanceAsync(frame.Instance);
		if (frame.Run.Aborted || frame.Parent is not { } parent || parent.Instance.Status != ProcessInstanceStatus.Running || frame.Caller is not { } caller)
		{
			return;
		}
		if (failed)
		{
			caller.SetState(ExecutionToken.FailedState);
			await _store.SaveTokenAsync(caller);
			frame.Run.Trace.Add($"CallActivityFailed: {caller.CurrentNodeId} -> {frame.Model.ProcessId}");
			return;
		}

		frame.Run.Trace.Add($"CallActivityCompleted: {caller.CurrentNodeId} -> {frame.Model.ProcessId}");
		await ContinueToNextNodeAsync(caller.CurrentNodeId, caller, parent.Model, frame.Run.Trace, cancellationToken);
	}
}
