using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Janitor;

/// <summary>
/// Configures a task to be scheduled with <see cref="IJanitor.Schedule(Action{ScheduledTaskBuilder})"/>.
/// </summary>
/// <remarks>
/// <see cref="WithName(string)"/>, <see cref="WithSchedule(ISchedule)"/> and <see cref="WithScheduledTask(Delegate)"/>
/// are required. <see cref="WithStateHandler(Delegate)"/> is optional.
/// </remarks>
public sealed class ScheduledTaskBuilder
{
    private string? _name;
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
            throw new InvalidOperationException($"The task '{_name}' must have a schedule. Call {nameof(WithSchedule)} when scheduling the task.");
        }

        if (_taskInvoker is null)
        {
            throw new InvalidOperationException($"The task '{_name}' must have something to execute. Call {nameof(WithScheduledTask)} when scheduling the task.");
        }

        return new ScheduledTask(_name, _schedule, _taskInvoker, _stateHandlerInvoker, scopeFactory, timeProvider, logger, onDeleted);
    }
}
