using Cronos;

namespace Janitor;

/// <summary>
/// A schedule that follows a cron expression. Expressions are parsed by the
/// <see href="https://github.com/HangfireIO/Cronos">Cronos</see> library.
/// </summary>
/// <remarks>
/// Both the standard format with five fields (minute, hour, day of month, month and day of week) and a format with
/// six fields, where the first field is seconds, are supported. So are macros such as <c>@daily</c> and <c>@hourly</c>.
/// </remarks>
public sealed class CronSchedule : ISchedule
{
    private readonly CronExpression _cronExpression;

    /// <summary>
    /// Initializes a new instance of the <see cref="CronSchedule"/> class.
    /// </summary>
    /// <param name="expression">
    /// The cron expression. It has five fields, or six fields when the first field is seconds. Macros such as
    /// <c>@daily</c> are also supported.
    /// </param>
    /// <param name="timeZone">
    /// The time zone the expression is evaluated in. Defaults to UTC. In a time zone with daylight saving time,
    /// <c>0 7 * * *</c> executes at 07:00 local time all year, rather than at 07:00 UTC.
    /// </param>
    /// <exception cref="ArgumentNullException">The expression is null.</exception>
    /// <exception cref="ArgumentException">The expression is empty or consists only of white space.</exception>
    /// <exception cref="FormatException">The expression isn't a valid cron expression.</exception>
    public CronSchedule(string expression, TimeZoneInfo? timeZone = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(expression);
        var fieldCount = expression.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
        _cronExpression = CronExpression.Parse(expression, fieldCount == 6 ? CronFormat.IncludeSeconds : CronFormat.Standard);
        Expression = expression;
        TimeZone = timeZone ?? TimeZoneInfo.Utc;
    }

    /// <summary>
    /// Gets the cron expression.
    /// </summary>
    public string Expression { get; }

    /// <summary>
    /// Gets the time zone the expression is evaluated in.
    /// </summary>
    public TimeZoneInfo TimeZone { get; }

    /// <inheritdoc />
    public DateTime? GetNext(DateTime utcNow) => _cronExpression.GetNextOccurrence(utcNow, TimeZone);
}
