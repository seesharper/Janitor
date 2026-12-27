using Microsoft.Extensions.Logging;

namespace Janitor;

/// <summary>
/// Structured log messages used by the janitor.
/// </summary>
internal static partial class Log
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Janitor started with {TaskCount} task(s).")]
    public static partial void JanitorStarted(ILogger logger, int taskCount);

    [LoggerMessage(EventId = 2, Level = LogLevel.Information, Message = "Janitor is stopping. Waiting for {TaskCount} task(s) to stop.")]
    public static partial void JanitorStopping(ILogger logger, int taskCount);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Janitor stopped.")]
    public static partial void JanitorStopped(ILogger logger);

    [LoggerMessage(EventId = 4, Level = LogLevel.Debug, Message = "Changing state from '{OldState}' to '{NewState}' for task '{TaskName}'")]
    public static partial void StateChanged(ILogger logger, string taskName, TaskState oldState, TaskState newState);

    [LoggerMessage(EventId = 5, Level = LogLevel.Debug, Message = "Scheduled task '{TaskName}' for execution at {NextOccurrence} (UTC). Time to wait is {WaitTime}.")]
    public static partial void OccurrenceScheduled(ILogger logger, string taskName, DateTime nextOccurrence, TimeSpan waitTime);

    [LoggerMessage(EventId = 6, Level = LogLevel.Debug, Message = "Task '{TaskName}' has no more occurrences and will be deleted.")]
    public static partial void NoMoreOccurrences(ILogger logger, string taskName);

    [LoggerMessage(EventId = 7, Level = LogLevel.Debug, Message = "Skipping the occurrence at {Occurrence} (UTC) for task '{TaskName}' because the task is paused.")]
    public static partial void OccurrenceSkipped(ILogger logger, string taskName, DateTime occurrence);

    [LoggerMessage(EventId = 8, Level = LogLevel.Error, Message = "Failed to execute background task '{TaskName}'")]
    public static partial void TaskFailed(ILogger logger, Exception exception, string taskName);

    [LoggerMessage(EventId = 9, Level = LogLevel.Debug, Message = "Execution of task '{TaskName}' was cancelled.")]
    public static partial void ExecutionCanceled(ILogger logger, string taskName);

    [LoggerMessage(EventId = 10, Level = LogLevel.Error, Message = "Failed to invoke state handler for task '{TaskName}'")]
    public static partial void StateHandlerFailed(ILogger logger, Exception exception, string taskName);

    [LoggerMessage(EventId = 11, Level = LogLevel.Error, Message = "Failed to get the next occurrence for task '{TaskName}'. The task has been stopped.")]
    public static partial void ScheduleFailed(ILogger logger, Exception exception, string taskName);

    [LoggerMessage(EventId = 12, Level = LogLevel.Information, Message = "Replacing the existing task '{TaskName}'. The existing task will be deleted.")]
    public static partial void TaskReplaced(ILogger logger, string taskName);

    [LoggerMessage(EventId = 13, Level = LogLevel.Warning, Message = "The '{Operation}' operation for task '{TaskName}' was requested from inside a scheduled task or state handler and failed.")]
    public static partial void QueuedOperationFailed(ILogger logger, Exception exception, string operation, string taskName);

    [LoggerMessage(EventId = 14, Level = LogLevel.Critical, Message = "Unexpected error while handling a command for task '{TaskName}'.")]
    public static partial void UnexpectedError(ILogger logger, Exception exception, string taskName);

    [LoggerMessage(EventId = 15, Level = LogLevel.Debug, Message = "The occurrence at {Occurrence} (UTC) for task '{TaskName}' is due while the task is executing. It will execute when the current execution has completed.")]
    public static partial void OccurrenceDueDuringExecution(ILogger logger, string taskName, DateTime occurrence);
}
