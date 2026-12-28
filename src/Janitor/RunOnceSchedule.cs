namespace Janitor;

/// <summary>
/// An <see cref="ISchedule"/> that executes a task once, at a given point in time.
/// </summary>
/// <remarks>
/// The task is deleted after it has executed. If the point in time has already passed when the task is scheduled,
/// the task is deleted without executing.
/// </remarks>
public class RunOnceSchedule : ISchedule
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RunOnceSchedule"/> class.
    /// </summary>
    /// <param name="runAtUtc">
    /// When to execute the task. Times with <see cref="DateTimeKind.Local"/> are converted to UTC, and times with
    /// <see cref="DateTimeKind.Unspecified"/> are treated as UTC.
    /// </param>
    public RunOnceSchedule(DateTime runAtUtc)
        => RunAtUtc = runAtUtc.Kind switch
        {
            DateTimeKind.Local => runAtUtc.ToUniversalTime(),
            DateTimeKind.Unspecified => DateTime.SpecifyKind(runAtUtc, DateTimeKind.Utc),
            _ => runAtUtc,
        };

    /// <summary>
    /// Gets the point in time (UTC) at which the task executes.
    /// </summary>
    public DateTime RunAtUtc { get; }

    /// <inheritdoc />
    public DateTime? GetNext(DateTime utcNow) => RunAtUtc < utcNow ? null : RunAtUtc;
}
