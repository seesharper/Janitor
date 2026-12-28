namespace Janitor;

/// <summary>
/// An <see cref="ISchedule"/> that executes a task at a fixed interval.
/// </summary>
/// <remarks>
/// The first execution is one interval after the task starts following its schedule. After that, the interval is
/// measured from when the previous execution completed, so executions never pile up behind a slow execution.
/// </remarks>
public sealed class IntervalSchedule : ISchedule
{
    /// <summary>
    /// Initializes a new instance of the <see cref="IntervalSchedule"/> class.
    /// </summary>
    /// <param name="interval">The time between executions.</param>
    /// <exception cref="ArgumentOutOfRangeException">The interval is zero or negative.</exception>
    public IntervalSchedule(TimeSpan interval)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        Interval = interval;
    }

    /// <summary>
    /// Gets the time between executions.
    /// </summary>
    public TimeSpan Interval { get; }

    /// <inheritdoc />
    public DateTime? GetNext(DateTime utcNow) => utcNow + Interval;
}
