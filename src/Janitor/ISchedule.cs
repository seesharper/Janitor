namespace Janitor;

/// <summary>
/// Decides when a task executes.
/// </summary>
public interface ISchedule
{
    /// <summary>
    /// Gets the next point in time (UTC) at which the task should execute.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The task is deleted when this method returns null, a point in time before <paramref name="utcNow"/>, or a point
    /// in time that isn't after the previous occurrence.
    /// </para>
    /// <para>
    /// If this method throws, the task changes to <see cref="TaskState.Failed"/> and is then stopped.
    /// </para>
    /// <para>
    /// Return times in UTC. Times with <see cref="DateTimeKind.Local"/> are converted to UTC, and times with
    /// <see cref="DateTimeKind.Unspecified"/> are treated as UTC.
    /// </para>
    /// </remarks>
    /// <param name="utcNow">
    /// The current time (UTC). If the previous occurrence is later than the current time (for instance because the clock
    /// has been turned back), the previous occurrence is passed instead.
    /// </param>
    /// <returns>The next point in time (UTC) at which the task should execute, or null if it shouldn't execute again.</returns>
    DateTime? GetNext(DateTime utcNow);
}
