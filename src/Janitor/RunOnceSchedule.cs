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
    private readonly DateTime _runAtUtc;

    /// <summary>
    /// Initializes a new instance of the <see cref="RunOnceSchedule"/> class.
    /// </summary>
    /// <param name="runAtUtc">
    /// When to execute the task. Times with <see cref="DateTimeKind.Local"/> are converted to UTC, and times with
    /// <see cref="DateTimeKind.Unspecified"/> are treated as UTC.
    /// </param>
    public RunOnceSchedule(DateTime runAtUtc)
        => _runAtUtc = runAtUtc.Kind == DateTimeKind.Local ? runAtUtc.ToUniversalTime() : runAtUtc;

    /// <inheritdoc />
    public DateTime? GetNext(DateTime utcNow) => _runAtUtc < utcNow ? null : _runAtUtc;
}
