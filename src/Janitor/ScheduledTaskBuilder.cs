using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Janitor;

/// <summary>
/// Configures a task to be scheduled with <see cref="IJanitor.Schedule(Action{ScheduledTaskBuilder})"/>.
/// </summary>
/// <remarks>
/// A name, a schedule and a delegate to execute are required. The schedule is set with <see cref="WithSchedule(ISchedule)"/>,
/// or with <see cref="WithCronSchedule(string, TimeZoneInfo?)"/>, <see cref="WithIntervalSchedule(TimeSpan)"/> or
/// <see cref="WithRunOnceSchedule(DateTime)"/> for the schedules that come with Janitor. <see cref="WithCategory(string)"/>
/// and <see cref="WithStateHandler(Delegate)"/> are optional.
/// </remarks>
public sealed class ScheduledTaskBuilder
{
    private string? _name;
    private string _category = ScheduledTask.DefaultCategory;
    private ISchedule? _schedule;
    private DelegateInvoker? _taskInvoker;
    private DelegateInvoker? _stateHandlerInvoker;

    internal ScheduledTaskBuilder()
    {
    }

    /// <summary>
    /// Sets the name that identifies the task. Scheduling a task with the same name as an existing
    /// task replaces (and deletes) the existing task.
    /// </summary>
    /// <param name="name">The name of the task.</param>
    /// <returns>The builder, for chaining.</returns>
    public ScheduledTaskBuilder WithName(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        _name = name;
        return this;
    }

    /// <summary>
    /// Places the task in a category, for instance to group tasks when listing them. A task that isn't given a
    /// category belongs to <see cref="ScheduledTask.DefaultCategory"/>.
    /// </summary>
    /// <remarks>
    /// The category doesn't identify the task. Task names are unique across categories, so scheduling a task with the
    /// name of an existing task replaces it, also when the existing task is in another category.
    /// </remarks>
    /// <param name="category">The category of the task.</param>
    /// <returns>The builder, for chaining.</returns>
    public ScheduledTaskBuilder WithCategory(string category)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(category);
        _category = category;
        return this;
    }

    /// <summary>
    /// Sets the <see cref="ISchedule"/> that decides when the task executes.
    /// </summary>
    /// <param name="schedule">The schedule for the task.</param>
    /// <returns>The builder, for chaining.</returns>
    public ScheduledTaskBuilder WithSchedule(ISchedule schedule)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        _schedule = schedule;
        return this;
    }

    /// <summary>
    /// Executes the task according to a cron expression. Short for
    /// <c>WithSchedule(new CronSchedule(expression, timeZone))</c>.
    /// </summary>
    /// <param name="expression">
    /// The cron expression. It has five fields, or six fields when the first field is seconds. Macros such as
    /// <c>@daily</c> are also supported.
    /// </param>
    /// <param name="timeZone">The time zone the expression is evaluated in. Defaults to UTC.</param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentNullException">The expression is null.</exception>
    /// <exception cref="ArgumentException">The expression is empty or consists only of white space.</exception>
    /// <exception cref="FormatException">The expression isn't a valid cron expression.</exception>
    /// <seealso cref="CronSchedule"/>
    public ScheduledTaskBuilder WithCronSchedule(string expression, TimeZoneInfo? timeZone = null)
        => WithSchedule(new CronSchedule(expression, timeZone));

    /// <summary>
    /// Executes the task at a fixed interval. Short for <c>WithSchedule(new IntervalSchedule(interval))</c>.
    /// </summary>
    /// <param name="interval">
    /// The time between executions, measured from when the previous scheduled execution completed. Executing the task
    /// with <see cref="IJanitor.Run(string)"/> doesn't affect the schedule.
    /// </param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The interval is zero or negative.</exception>
    /// <seealso cref="IntervalSchedule"/>
    public ScheduledTaskBuilder WithIntervalSchedule(TimeSpan interval)
        => WithSchedule(new IntervalSchedule(interval));

    /// <summary>
    /// Executes the task once, at the given point in time, and then deletes it. Short for
    /// <c>WithSchedule(new RunOnceSchedule(runAtUtc))</c>.
    /// </summary>
    /// <param name="runAtUtc">
    /// When to execute the task. Times with <see cref="DateTimeKind.Local"/> are converted to UTC, and times with
    /// <see cref="DateTimeKind.Unspecified"/> are treated as UTC.
    /// </param>
    /// <returns>The builder, for chaining.</returns>
    /// <seealso cref="RunOnceSchedule"/>
    public ScheduledTaskBuilder WithRunOnceSchedule(DateTime runAtUtc)
        => WithSchedule(new RunOnceSchedule(runAtUtc));

    /// <summary>
    /// Sets the delegate to execute.
    /// </summary>
    /// <param name="taskHandler">
    /// The delegate to execute. It can return <see langword="void"/>, <see cref="Task"/>, <see cref="Task{TResult}"/>,
    /// <see cref="ValueTask"/> or <see cref="ValueTask{TResult}"/> and can take the following parameters:
    /// <list type="bullet">
    /// <item><see cref="CancellationToken"/>: cancelled when the task is stopped or deleted, or the janitor stops.</item>
    /// <item><see cref="IServiceScope"/>: the scope created for this execution.</item>
    /// <item>Any service registered in the container, resolved from that scope.</item>
    /// </list>
    /// </param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentException">The delegate has an unsupported return type or parameter.</exception>
    public ScheduledTaskBuilder WithScheduledTask(Delegate taskHandler)
    {
        ArgumentNullException.ThrowIfNull(taskHandler);
        _taskInvoker = DelegateInvoker.ForScheduledTask(taskHandler, nameof(taskHandler));
        return this;
    }

    /// <summary>
    /// Sets a delegate that is invoked every time the state of the task changes.
    /// </summary>
    /// <param name="handler">
    /// The delegate to invoke. It can return <see langword="void"/>, <see cref="Task"/>, <see cref="Task{TResult}"/>,
    /// <see cref="ValueTask"/> or <see cref="ValueTask{TResult}"/> and can take the following parameters:
    /// <list type="bullet">
    /// <item><see cref="string"/>: the name of the task.</item>
    /// <item><see cref="TaskState"/>: the new state.</item>
    /// <item><see cref="Exception"/>: the exception that caused the <see cref="TaskState.Failed"/> state, otherwise null.</item>
    /// <item><see cref="IServiceScope"/>: the scope created for this invocation.</item>
    /// <item>Any service registered in the container, resolved from that scope.</item>
    /// </list>
    /// Handlers for a task are invoked one at a time, in the order the state changes happen.
    /// </param>
    /// <returns>The builder, for chaining.</returns>
    /// <exception cref="ArgumentException">The delegate has an unsupported return type or parameter.</exception>
    public ScheduledTaskBuilder WithStateHandler(Delegate handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _stateHandlerInvoker = DelegateInvoker.ForStateHandler(handler, nameof(handler));
        return this;
    }

    internal ScheduledTask Build(IServiceScopeFactory scopeFactory, TimeProvider timeProvider, ILogger logger, Action<ScheduledTask> onDeleted)
    {
        if (_name is null)
        {
            throw new InvalidOperationException($"The task must have a name. Call {nameof(WithName)} when scheduling the task.");
        }

        if (_schedule is null)
        {
            throw new InvalidOperationException($"The task '{_name}' must have a schedule. Call {nameof(WithSchedule)}, {nameof(WithCronSchedule)}, {nameof(WithIntervalSchedule)} or {nameof(WithRunOnceSchedule)} when scheduling the task.");
        }

        if (_taskInvoker is null)
        {
            throw new InvalidOperationException($"The task '{_name}' must have something to execute. Call {nameof(WithScheduledTask)} when scheduling the task.");
        }

        return new ScheduledTask(_name, _category, _schedule, _taskInvoker, _stateHandlerInvoker, scopeFactory, timeProvider, logger, onDeleted);
    }
}
