namespace Janitor;

/// <summary>
/// Schedules and manages background tasks.
/// </summary>
/// <remarks>
/// <para>
/// All members are thread safe. Operations on a task complete when the task has reached its new state and the
/// task's state handler has been invoked for it.
/// </para>
/// <para>
/// Operations called from inside a scheduled task or a state handler are queued, and the returned task completes
/// immediately without waiting for them. Waiting there could deadlock, for instance when a task deletes itself.
/// </para>
/// <para>
/// Enumerating the janitor returns a snapshot of the scheduled tasks.
/// </para>
/// </remarks>
public interface IJanitor : IEnumerable<ScheduledTask>
{
    /// <summary>
    /// Starts executing tasks according to their schedules, and keeps doing so until <paramref name="cancellationToken"/> is cancelled.
    /// </summary>
    /// <remarks>
    /// When <paramref name="cancellationToken"/> is cancelled, every task is stopped (executing tasks have their
    /// <see cref="CancellationToken"/> cancelled) and the returned task completes once they have all stopped.
    /// Tasks can be scheduled before the janitor is started. The janitor can be started again once the returned task has completed.
    /// </remarks>
    /// <param name="cancellationToken">The <see cref="CancellationToken"/> used to stop the janitor.</param>
    /// <returns>A task that completes when the janitor has stopped.</returns>
    /// <exception cref="InvalidOperationException">The janitor is already running.</exception>
    Task Start(CancellationToken cancellationToken);

    /// <summary>
    /// Pauses a task. The task keeps its schedule, but occurrences are skipped until it is resumed.
    /// </summary>
    /// <remarks>
    /// If the task is executing, the execution runs to completion and the task is paused afterwards.
    /// A task that isn't scheduled (not started or stopped) will start in the paused state.
    /// </remarks>
    /// <param name="taskName">The name of the task to pause.</param>
    /// <exception cref="KeyNotFoundException">No task with the given name exists.</exception>
    Task Pause(string taskName);

    /// <summary>
    /// Resumes a paused task.
    /// </summary>
    /// <param name="taskName">The name of the task to resume.</param>
    /// <exception cref="KeyNotFoundException">No task with the given name exists.</exception>
    Task Resume(string taskName);

    /// <summary>
    /// Deletes a task. An executing task has its <see cref="CancellationToken"/> cancelled.
    /// </summary>
    /// <remarks>
    /// The returned task completes when the task has been removed from the janitor, which for an executing task
    /// is when the execution has completed.
    /// </remarks>
    /// <param name="taskName">The name of the task to delete.</param>
    /// <exception cref="KeyNotFoundException">No task with the given name exists.</exception>
    Task Delete(string taskName);

    /// <summary>
    /// Starts a task that has been stopped.
    /// </summary>
    /// <remarks>
    /// The task starts following its schedule if the janitor is running, otherwise when the janitor is started.
    /// If the task is being stopped, it is started again as soon as it has stopped.
    /// </remarks>
    /// <param name="taskName">The name of the task to start.</param>
    /// <exception cref="KeyNotFoundException">No task with the given name exists.</exception>
    /// <exception cref="InvalidOperationException">The task is being deleted.</exception>
    Task Start(string taskName);

    /// <summary>
    /// Stops a task. An executing task has its <see cref="CancellationToken"/> cancelled.
    /// </summary>
    /// <remarks>
    /// The returned task completes when the task has stopped, which for an executing task is when the execution has completed.
    /// A stopped task stays in the janitor and can be started again with <see cref="Start(string)"/>.
    /// </remarks>
    /// <param name="taskName">The name of the task to stop.</param>
    /// <exception cref="KeyNotFoundException">No task with the given name exists.</exception>
    Task Stop(string taskName);

    /// <summary>
    /// Schedules a task. If a task with the same name exists, it is deleted and replaced by the new task.
    /// </summary>
    /// <remarks>
    /// The task starts following its schedule right away if the janitor is running, otherwise when the janitor is started.
    /// </remarks>
    /// <param name="configureBuilder">Configures the task to schedule.</param>
    /// <returns>The janitor, so that calls can be chained.</returns>
    /// <exception cref="InvalidOperationException">The name, schedule or delegate to execute is missing.</exception>
    IJanitor Schedule(Action<ScheduledTaskBuilder> configureBuilder);

    /// <summary>
    /// Executes a task right away, without waiting for its schedule. Useful for testing scheduled tasks.
    /// </summary>
    /// <remarks>
    /// Executions of a task never overlap: if the task is executing, this execution starts when the current one has completed.
    /// The schedule of the task isn't affected, and the task can also be executed when it is paused, stopped or the
    /// janitor isn't running. Exceptions thrown by the task are rethrown to the caller.
    /// </remarks>
    /// <param name="taskName">The name of the task to execute.</param>
    /// <returns>A task that completes when the execution has completed.</returns>
    /// <exception cref="KeyNotFoundException">No task with the given name exists.</exception>
    /// <exception cref="InvalidOperationException">The task is being deleted.</exception>
    Task Run(string taskName);
}
