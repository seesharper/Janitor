using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Janitor;

/// <summary>
/// A task that has been scheduled with the <see cref="IJanitor"/>.
/// </summary>
/// <remarks>
/// Each task has a single command loop that makes every state change, so the state can never be
/// changed by two callers at once. The scheduled delegate and the state handler run outside of
/// that loop, which means that slow or failing user code can't block it.
/// </remarks>
public sealed class ScheduledTask
{
    /// <summary>
    /// Long waits are split into intervals of at most this length, so that changes to the system
    /// clock, or the machine being suspended, are picked up within this interval.
    /// </summary>
    internal static readonly TimeSpan MaxWaitInterval = TimeSpan.FromMinutes(1);

    // True while the scheduled delegate or a state handler is running. Janitor operations called from
    // there are queued but not awaited, since they might otherwise end up waiting for themselves.
    private static readonly AsyncLocal<bool> s_insideCallback = new();

    private readonly ISchedule _schedule;
    private readonly DelegateInvoker _taskInvoker;
    private readonly DelegateInvoker? _stateHandlerInvoker;
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly Action<ScheduledTask> _onDeleted;
    private readonly Channel<Command> _commands = Channel.CreateUnbounded<Command>(new UnboundedChannelOptions { SingleReader = true });

    // The fields below are only accessed by the command loop.
    private readonly Queue<TaskCompletionSource> _queuedRuns = new();
    private readonly List<TaskCompletionSource> _awaitingStopOrDelete = [];
    private bool _enabled = true;
    private bool _janitorRunning;
    private bool _paused;
    private bool _executing;
    private bool _occurrenceDueDuringExecution;
    private TaskState _stateBeforeExecution;
    private DateTime? _lastOccurrence;
    private DateTime _pendingOccurrence;
    private CancellationTokenSource? _waitCts;
    private long _waitGeneration;
    private CancellationTokenSource? _executionCts;
    private Task? _executionCancellation;
    private Task _notifications = Task.CompletedTask;

    // Written by the command loop, read from any thread.
    private volatile TaskState _state = TaskState.ScheduleRequested;
    private long _nextOccurrenceTicks;

    internal ScheduledTask(
        string name,
        ISchedule schedule,
        DelegateInvoker taskInvoker,
        DelegateInvoker? stateHandlerInvoker,
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        ILogger logger,
        Action<ScheduledTask> onDeleted)
    {
        Name = name;
        _schedule = schedule;
        _taskInvoker = taskInvoker;
        _stateHandlerInvoker = stateHandlerInvoker;
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _logger = logger;
        _onDeleted = onDeleted;

        // The command loop lives as long as the task, so it must not capture the caller's ExecutionContext
        // (AsyncLocals, Activity.Current, logging scopes). Work started by the loop inherits its empty context.
        WithoutExecutionContextFlow(() =>
        {
            EnqueueNotification(TaskState.ScheduleRequested, exception: null);
            _ = Task.Run(ProcessCommandsAsync);
        });
    }

    private enum Operation
    {
        Start,
        Stop,
        Delete,
        Pause,
        Resume,
        Run,
        Shutdown,
    }

    /// <summary>
    /// Gets the name of the task.
    /// </summary>
    public string Name { get; }

    /// <summary>
    /// Gets the current state of the task.
    /// </summary>
    public TaskState State => _state;

    /// <summary>
    /// Gets the point in time (UTC) of the next occurrence, or of the occurrence that is currently
    /// executing. Null when the task isn't scheduled.
    /// </summary>
    public DateTime? NextOccurrence
    {
        get
        {
            var ticks = Interlocked.Read(ref _nextOccurrenceTicks);
            return ticks == 0 ? null : new DateTime(ticks, DateTimeKind.Utc);
        }
    }

    private DateTime UtcNow => _timeProvider.GetUtcNow().UtcDateTime;

    private bool IsActive => _janitorRunning && _enabled;

    private bool IsStopOrDeletePending => _state is TaskState.StopRequested or TaskState.DeleteRequested;

    /// <summary>
    /// Tells the task that the janitor has started. Enabled tasks start following their schedule.
    /// </summary>
    internal void Activate() => _commands.Writer.TryWrite(new ActivateCommand());

    /// <summary>
    /// Tells the task that the janitor is stopping. Completes when the task has stopped.
    /// </summary>
    internal Task ShutdownAsync() => Send(Operation.Shutdown);

    internal Task StartAsync() => Send(Operation.Start);

    internal Task StopAsync() => Send(Operation.Stop);

    internal Task DeleteAsync() => Send(Operation.Delete);

    internal Task PauseAsync() => Send(Operation.Pause);

    internal Task ResumeAsync() => Send(Operation.Resume);

    internal Task RunAsync() => Send(Operation.Run);

    private Task Send(Operation operation)
    {
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_commands.Writer.TryWrite(new OperationCommand(operation, reply)))
        {
            ReplyForDeletedTask(operation, reply);
        }

        if (!s_insideCallback.Value)
        {
            return reply.Task;
        }

        // Called from inside the scheduled task or a state handler. The operation might have to wait
        // for that very callback to complete, so we don't wait for it. Failures are logged instead.
        reply.Task.ContinueWith(
            completed => Log.QueuedOperationFailed(_logger, completed.Exception!.InnerException!, operation.ToString(), Name),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return Task.CompletedTask;
    }

    private void ReplyForDeletedTask(Operation operation, TaskCompletionSource reply)
    {
        if (operation is Operation.Start or Operation.Run)
        {
            reply.TrySetException(new InvalidOperationException($"The task '{Name}' has been deleted."));
        }
        else
        {
            reply.TrySetResult();
        }
    }

    private async Task ProcessCommandsAsync()
    {
        await foreach (var command in _commands.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                Handle(command);
            }
            catch (Exception ex)
            {
                // Not expected. Keep the loop alive so that the task can still be controlled.
                Log.UnexpectedError(_logger, ex, Name);
                (command as OperationCommand)?.Reply.TrySetException(ex);
            }

            if (_state == TaskState.Deleted)
            {
                break;
            }
        }

        // Answer anything that was sent after the task was deleted.
        _commands.Writer.TryComplete();
        while (_commands.Reader.TryRead(out var command))
        {
            if (command is OperationCommand operationCommand)
            {
                ReplyForDeletedTask(operationCommand.Operation, operationCommand.Reply);
            }
        }
    }

    private void Handle(Command command)
    {
        switch (command)
        {
            case ActivateCommand:
                OnActivate();
                break;
            case DueCommand due:
                OnDue(due.Generation);
                break;
            case ExecutionCompletedCommand completed:
                OnExecutionCompleted(completed);
                break;
            case OperationCommand { Operation: Operation.Start } start:
                OnStart(start.Reply);
                break;
            case OperationCommand { Operation: Operation.Stop } stop:
                OnStop(stop.Reply);
                break;
            case OperationCommand { Operation: Operation.Delete } delete:
                OnDelete(delete.Reply);
                break;
            case OperationCommand { Operation: Operation.Pause } pause:
                OnPause(pause.Reply);
                break;
            case OperationCommand { Operation: Operation.Resume } resume:
                OnResume(resume.Reply);
                break;
            case OperationCommand { Operation: Operation.Run } run:
                OnRun(run.Reply);
                break;
            case OperationCommand { Operation: Operation.Shutdown } shutdown:
                OnShutdown(shutdown.Reply);
                break;
        }
    }

    private void OnActivate()
    {
        _janitorRunning = true;

        // A task that is executing (a manual run) starts its schedule when the execution completes.
        if (_enabled && !_executing && _state is TaskState.ScheduleRequested or TaskState.Stopped)
        {
            if (_state == TaskState.Stopped)
            {
                TransitionTo(TaskState.ScheduleRequested);
            }

            BeginScheduling();
        }
    }

    private void OnShutdown(TaskCompletionSource reply)
    {
        _janitorRunning = false;

        if (IsStopOrDeletePending)
        {
            _awaitingStopOrDelete.Add(reply);
        }
        else if (!_executing && _state is TaskState.ScheduleRequested or TaskState.Stopped)
        {
            ReplyWhenNotified(reply);
        }
        else
        {
            RequestStopOrDelete(TaskState.StopRequested, reply);
        }
    }

    private void OnStart(TaskCompletionSource reply)
    {
        if (_state == TaskState.DeleteRequested)
        {
            reply.TrySetException(new InvalidOperationException($"The task '{Name}' is being deleted and can't be started."));
            return;
        }

        _enabled = true;

        if (_state == TaskState.StopRequested)
        {
            // The task is restarted as soon as the pending stop has completed.
            _awaitingStopOrDelete.Add(reply);
            return;
        }

        if (_executing)
        {
            // A manual run of a stopped task is in progress. When it completes, the task either starts
            // following its schedule (if the janitor is running) or goes back to 'ScheduleRequested'.
            if (_stateBeforeExecution == TaskState.Stopped)
            {
                _stateBeforeExecution = TaskState.ScheduleRequested;
            }
        }
        else if (_state is TaskState.Stopped or TaskState.ScheduleRequested)
        {
            if (_state == TaskState.Stopped)
            {
                TransitionTo(TaskState.ScheduleRequested);
            }

            if (_janitorRunning)
            {
                BeginScheduling();
            }
        }

        ReplyWhenNotified(reply);
    }

    private void OnStop(TaskCompletionSource reply)
    {
        _enabled = false;

        if (IsStopOrDeletePending)
        {
            _awaitingStopOrDelete.Add(reply);
        }
        else if (_state == TaskState.Stopped)
        {
            ReplyWhenNotified(reply);
        }
        else
        {
            RequestStopOrDelete(TaskState.StopRequested, reply);
        }
    }

    private void OnDelete(TaskCompletionSource reply)
    {
        _enabled = false;

        if (_state == TaskState.DeleteRequested)
        {
            _awaitingStopOrDelete.Add(reply);
        }
        else
        {
            RequestStopOrDelete(TaskState.DeleteRequested, reply);
        }
    }

    private void OnPause(TaskCompletionSource reply)
    {
        _paused = true;

        // While executing, the task becomes 'Paused' when the execution completes.
        // A task that isn't scheduled stays as it is, and starts in the 'Paused' state.
        if (!_executing && _state is TaskState.Scheduled or TaskState.Failed)
        {
            TransitionTo(TaskState.Paused);
        }

        ReplyWhenNotified(reply);
    }

    private void OnResume(TaskCompletionSource reply)
    {
        _paused = false;

        if (_state == TaskState.Paused)
        {
            TransitionTo(TaskState.Scheduled);
        }

        ReplyWhenNotified(reply);
    }

    private void OnRun(TaskCompletionSource reply)
    {
        if (_state == TaskState.DeleteRequested)
        {
            reply.TrySetException(new InvalidOperationException($"The task '{Name}' is being deleted and can't be run."));
        }
        else if (_executing)
        {
            // Executions never overlap. This run starts when the current execution has completed.
            _queuedRuns.Enqueue(reply);
        }
        else
        {
            StartExecution(reply);
        }
    }

    private void OnDue(long generation)
    {
        if (_waitCts is null || generation != _waitGeneration)
        {
            // The wait was cancelled or replaced after this occurrence became due.
            return;
        }

        _waitCts.Dispose();
        _waitCts = null;
        _lastOccurrence = _pendingOccurrence;

        if (_paused)
        {
            Log.OccurrenceSkipped(_logger, Name, _pendingOccurrence);
            ScheduleNextOccurrence();
        }
        else if (_executing)
        {
            // A manual run is in progress. Execute this occurrence as soon as it has completed.
            _occurrenceDueDuringExecution = true;
        }
        else
        {
            StartExecution(runReply: null);
        }
    }

    private void OnExecutionCompleted(ExecutionCompletedCommand completed)
    {
        _executing = false;
        ReleaseExecutionCancellation();

        if (completed.Error is not null)
        {
            Log.TaskFailed(_logger, completed.Error, Name);
        }
        else if (completed.Canceled)
        {
            Log.ExecutionCanceled(_logger, Name);
        }

        if (IsStopOrDeletePending)
        {
            CompleteStopOrDelete();
        }
        else
        {
            if (completed.Error is not null)
            {
                TransitionTo(TaskState.Failed, completed.Error);
            }

            if (!IsActive)
            {
                // A manual run of a task that isn't following its schedule.
                TransitionTo(_stateBeforeExecution);
            }
            else if (completed.Error is null)
            {
                // After a failure the task stays 'Failed' until its next execution, so that the failure is visible.
                TransitionTo(_paused ? TaskState.Paused : TaskState.Scheduled);
            }
        }

        if (completed.RunReply is { } runReply)
        {
            ReplyWhenNotified(runReply, completed.Error, completed.Canceled);
        }

        if (_state == TaskState.Deleted)
        {
            return;
        }

        if (_queuedRuns.TryDequeue(out var queuedRun))
        {
            StartExecution(queuedRun);
        }
        else if (IsActive && _occurrenceDueDuringExecution)
        {
            _occurrenceDueDuringExecution = false;
            if (_paused)
            {
                Log.OccurrenceSkipped(_logger, Name, _pendingOccurrence);
                ScheduleNextOccurrence();
            }
            else
            {
                StartExecution(runReply: null);
            }
        }
        else if (IsActive && _waitCts is null)
        {
            ScheduleNextOccurrence();
        }
    }

    private void RequestStopOrDelete(TaskState requestedState, TaskCompletionSource? reply)
    {
        CancelWait();
        _occurrenceDueDuringExecution = false;
        TransitionTo(requestedState);

        if (reply is not null)
        {
            _awaitingStopOrDelete.Add(reply);
        }

        if (_executing)
        {
            // Completed by OnExecutionCompleted once the delegate has returned. CancelAsync runs any
            // callbacks registered on the token (user code) outside of the command loop.
            _executionCancellation ??= _executionCts!.CancelAsync();
        }
        else
        {
            CompleteStopOrDelete();
        }
    }

    private void CompleteStopOrDelete()
    {
        // Taken up front since a restart below can cause another (nested) stop or delete.
        var waiting = _awaitingStopOrDelete.ToArray();
        _awaitingStopOrDelete.Clear();

        Interlocked.Exchange(ref _nextOccurrenceTicks, 0);

        if (_state == TaskState.DeleteRequested)
        {
            _onDeleted(this);
            TransitionTo(TaskState.Deleted);
            var error = new InvalidOperationException($"The task '{Name}' has been deleted.");
            while (_queuedRuns.TryDequeue(out var queuedRun))
            {
                queuedRun.TrySetException(error);
            }
        }
        else
        {
            TransitionTo(TaskState.Stopped);
            if (IsActive)
            {
                // Start was requested while the task was stopping.
                TransitionTo(TaskState.ScheduleRequested);
                BeginScheduling();
            }
        }

        foreach (var reply in waiting)
        {
            ReplyWhenNotified(reply);
        }
    }

    private void BeginScheduling()
    {
        TransitionTo(_paused ? TaskState.Paused : TaskState.Scheduled);
        ScheduleNextOccurrence();
    }

    private void ScheduleNextOccurrence()
    {
        var now = UtcNow;

        // Ask for the occurrence after the previous one, even if we woke up a little early or the
        // clock has been turned back. Otherwise the same occurrence could be executed twice.
        var from = _lastOccurrence > now ? _lastOccurrence.Value : now;

        DateTime? next;
        try
        {
            next = _schedule.GetNext(from);
        }
        catch (Exception ex)
        {
            Log.ScheduleFailed(_logger, ex, Name);
            _enabled = false;
            TransitionTo(TaskState.Failed, ex);
            RequestStopOrDelete(TaskState.StopRequested, reply: null);
            return;
        }

        // The previous occurrence may be passed back to the schedule, and some schedules (Cronos for instance)
        // require DateTimeKind.Utc.
        next = next?.Kind switch
        {
            DateTimeKind.Local => next.Value.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(next.Value, DateTimeKind.Utc),
            _ => next,
        };

        // A schedule is finished when it returns null, a point in time that has passed, or an
        // occurrence that isn't after the previous one.
        if (next is null || next < now || next <= _lastOccurrence)
        {
            Log.NoMoreOccurrences(_logger, Name);
            RequestStopOrDelete(TaskState.DeleteRequested, reply: null);
            return;
        }

        StartWaiting(next.Value);
        Log.OccurrenceScheduled(_logger, Name, next.Value, next.Value - now);
    }

    private void StartWaiting(DateTime dueUtc)
    {
        var cts = new CancellationTokenSource();
        _waitCts = cts;
        _pendingOccurrence = dueUtc;

        // Runs synchronously until the timer has been created.
        _ = WaitUntilDueAsync(dueUtc, ++_waitGeneration, cts.Token);
        Interlocked.Exchange(ref _nextOccurrenceTicks, dueUtc.Ticks);
    }

    private void CancelWait()
    {
        if (_waitCts is null)
        {
            return;
        }

        // Only our own wait is registered on this token, so cancelling it synchronously is safe.
        _waitCts.Cancel();
        _waitCts.Dispose();
        _waitCts = null;
    }

    private async Task WaitUntilDueAsync(DateTime dueUtc, long generation, CancellationToken cancellationToken)
    {
        try
        {
            for (var remaining = dueUtc - UtcNow; remaining > TimeSpan.Zero; remaining = dueUtc - UtcNow)
            {
                // Round up to whole milliseconds (the timer resolution) so that we don't wake up before the
                // occurrence is due, and check the clock again at least every MaxWaitInterval.
                var delay = remaining < MaxWaitInterval
                    ? TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds))
                    : MaxWaitInterval;
                await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
            }

            _commands.Writer.TryWrite(new DueCommand(generation));
        }
        catch (OperationCanceledException)
        {
            // The task was stopped, deleted or shut down while waiting.
        }
    }

    private void StartExecution(TaskCompletionSource? runReply)
    {
        _executing = true;
        _stateBeforeExecution = _state;
        _executionCts = new CancellationTokenSource();
        var cancellationToken = _executionCts.Token;
        var runningNotification = TransitionTo(TaskState.Running);
        _ = Task.Run(() => ExecuteAsync(runningNotification, runReply, cancellationToken));
    }

    private async Task ExecuteAsync(Task runningNotification, TaskCompletionSource? runReply, CancellationToken cancellationToken)
    {
        s_insideCallback.Value = true;
        Exception? error = null;
        var canceled = false;
        try
        {
            // Let the state handler see 'Running' before the task starts.
            await runningNotification.ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            await using var scope = _scopeFactory.CreateAsyncScope();
            await _taskInvoker.InvokeAsync(new InvocationContext(Name, scope, cancellationToken)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            canceled = true;
        }
        catch (Exception ex)
        {
            // This includes an OperationCanceledException that we didn't cause (an HttpClient timeout for instance).
            error = ex;
        }

        _commands.Writer.TryWrite(new ExecutionCompletedCommand(error, canceled, runReply));
    }

    private void ReleaseExecutionCancellation()
    {
        var cts = _executionCts!;
        var cancellation = _executionCancellation;
        _executionCts = null;
        _executionCancellation = null;

        if (cancellation is null)
        {
            cts.Dispose();
        }
        else
        {
            // Dispose when the cancellation callbacks have finished running.
            cancellation.ContinueWith(_ => cts.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private Task TransitionTo(TaskState newState, Exception? exception = null)
    {
        var currentState = _state;
        if (!IsValidTransition(currentState, newState))
        {
            throw new InvalidOperationException($"Invalid state transition from '{currentState}' to '{newState}' for task '{Name}'.");
        }

        _state = newState;
        Log.StateChanged(_logger, Name, currentState, newState);
        return EnqueueNotification(newState, exception);
    }

    /// <summary>
    /// The state changes a task can go through. Anything else is a bug.
    /// </summary>
    private static bool IsValidTransition(TaskState from, TaskState to) => to switch
    {
        TaskState.ScheduleRequested => from is TaskState.Stopped
            or TaskState.Running or TaskState.Failed, // A manual run of a task that isn't scheduled has completed.
        TaskState.Scheduled => from is TaskState.ScheduleRequested or TaskState.Paused or TaskState.Running,
        TaskState.Paused => from is TaskState.ScheduleRequested or TaskState.Scheduled or TaskState.Running or TaskState.Failed,
        TaskState.Running => from is TaskState.ScheduleRequested or TaskState.Scheduled or TaskState.Paused or TaskState.Failed or TaskState.Stopped,
        TaskState.Failed => from is TaskState.Running
            or TaskState.Scheduled or TaskState.Paused or TaskState.Failed, // The schedule threw an exception.
        TaskState.StopRequested => from is TaskState.ScheduleRequested or TaskState.Scheduled or TaskState.Paused or TaskState.Running or TaskState.Failed,
        TaskState.Stopped => from is TaskState.StopRequested
            or TaskState.Running or TaskState.Failed, // A manual run of a stopped task has completed.
        TaskState.DeleteRequested => from is not (TaskState.DeleteRequested or TaskState.Deleted),
        TaskState.Deleted => from is TaskState.DeleteRequested,
        _ => false,
    };

    private Task EnqueueNotification(TaskState state, Exception? exception)
    {
        if (_stateHandlerInvoker is null)
        {
            return _notifications;
        }

        // State handlers for a task are invoked one at a time, in the order of the state changes.
        _notifications = _notifications.ContinueWith(
            _ => InvokeStateHandlerAsync(state, exception),
            CancellationToken.None,
            TaskContinuationOptions.DenyChildAttach,
            TaskScheduler.Default).Unwrap();
        return _notifications;
    }

    private async Task InvokeStateHandlerAsync(TaskState state, Exception? exception)
    {
        s_insideCallback.Value = true;
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            await _stateHandlerInvoker!.InvokeAsync(new InvocationContext(Name, scope, CancellationToken.None, state, exception)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.StateHandlerFailed(_logger, ex, Name);
        }
    }

    /// <summary>
    /// Completes the reply once the state handler has seen every state change made so far.
    /// </summary>
    private void ReplyWhenNotified(TaskCompletionSource reply, Exception? error = null, bool canceled = false)
    {
        _notifications.ContinueWith(
            _ =>
            {
                if (error is not null)
                {
                    reply.TrySetException(error);
                }
                else if (canceled)
                {
                    reply.TrySetCanceled();
                }
                else
                {
                    reply.TrySetResult();
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private static void WithoutExecutionContextFlow(Action action)
    {
        if (ExecutionContext.IsFlowSuppressed())
        {
            action();
            return;
        }

        using (ExecutionContext.SuppressFlow())
        {
            action();
        }
    }

    private abstract record Command;

    private sealed record ActivateCommand : Command;

    private sealed record OperationCommand(Operation Operation, TaskCompletionSource Reply) : Command;

    private sealed record DueCommand(long Generation) : Command;

    private sealed record ExecutionCompletedCommand(Exception? Error, bool Canceled, TaskCompletionSource? RunReply) : Command;
}
