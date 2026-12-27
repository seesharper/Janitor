namespace Janitor;

/// <summary>
/// Describes the state of a scheduled task.
/// </summary>
public enum TaskState
{
    /// <summary>
    /// The task has been scheduled or started, and will start following its schedule when the janitor is running.
    /// </summary>
    ScheduleRequested,

    /// <summary>
    /// The task is waiting for its next occurrence.
    /// </summary>
    Scheduled,

    /// <summary>
    /// The task is executing.
    /// </summary>
    Running,

    /// <summary>
    /// The task is paused. It keeps its schedule, but occurrences are skipped until it is resumed.
    /// </summary>
    Paused,

    /// <summary>
    /// The task has been asked to stop, and is waiting for its current execution to complete.
    /// </summary>
    StopRequested,

    /// <summary>
    /// The task has stopped. It can be started again.
    /// </summary>
    Stopped,

    /// <summary>
    /// The task has been asked to be deleted, and is waiting for its current execution to complete.
    /// </summary>
    DeleteRequested,

    /// <summary>
    /// The task has been deleted and removed from the janitor.
    /// </summary>
    Deleted,

    /// <summary>
    /// The most recent execution threw an exception. The task keeps its schedule and stays in this state until it executes again.
    /// Also reported, just before the task is stopped, when the <see cref="ISchedule"/> throws an exception.
    /// </summary>
    Failed,
}
