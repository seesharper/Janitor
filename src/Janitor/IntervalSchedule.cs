namespace Janitor;

/// <summary>
/// An <see cref="ISchedule"/> that executes a task at a fixed interval.
/// </summary>
/// <remarks>
/// <para>
/// The first execution is one interval after the task starts following its schedule. After that, the interval is
/// measured from when the previous scheduled execution completed, so executions never pile up behind a slow execution.
/// </para>
/// <para>
/// Executing the task with <see cref="IJanitor.Run(string)"/> doesn't affect the schedule. An occurrence that becomes
/// due while such an execution is in progress executes as soon as it has completed.
/// </para>
/// <para>
/// An interval too long to be represented as a point in time, such as <see cref="TimeSpan.MaxValue"/>, means that the
/// task never executes.
/// </para>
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
    public DateTime? GetNext(DateTime utcNow)
        => Interval >= DateTime.MaxValue - utcNow ? DateTime.SpecifyKind(DateTime.MaxValue, DateTimeKind.Utc) : utcNow + Interval;
}
