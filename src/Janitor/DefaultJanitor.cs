using System.Collections;
using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Janitor;

/// <summary>
/// The default <see cref="IJanitor"/> implementation.
/// </summary>
public class DefaultJanitor : IJanitor
{
    private readonly ConcurrentDictionary<string, ScheduledTask> _scheduledTasks = new();
    private readonly Lock _sync = new();
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;
    private Status _status;

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultJanitor"/> class that uses the system clock.
    /// </summary>
    /// <param name="serviceProvider">The <see cref="IServiceProvider"/> used to create a scope for each
    /// execution of a task or its state handler.</param>
    /// <param name="logger">The logger used by the janitor and its tasks.</param>
    public DefaultJanitor(IServiceProvider serviceProvider, ILogger<DefaultJanitor> logger)
        : this(serviceProvider, logger, TimeProvider.System)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="DefaultJanitor"/> class.
    /// </summary>
    /// <param name="serviceProvider">The <see cref="IServiceProvider"/> used to create a scope for each
    /// execution of a task or its state handler.</param>
    /// <param name="logger">The logger used by the janitor and its tasks.</param>
    /// <param name="timeProvider">The clock and timers used for scheduling. Replace it in tests to control time.</param>
    public DefaultJanitor(IServiceProvider serviceProvider, ILogger<DefaultJanitor> logger, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(serviceProvider);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _scopeFactory = serviceProvider.GetRequiredService<IServiceScopeFactory>();
        _logger = new SafeLogger(logger);
        _timeProvider = timeProvider;
    }

    private enum Status
    {
        Idle,
        Running,
        Stopping,
    }

    /// <inheritdoc />
    public async Task Start(CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        int taskCount;
        lock (_sync)
        {
            if (_status != Status.Idle)
            {
                throw new InvalidOperationException("The janitor is already running, or is still stopping.");
            }

            _status = Status.Running;
            var tasksToActivate = _scheduledTasks.Values;
            foreach (var task in tasksToActivate)
            {
                task.Activate();
            }

            taskCount = tasksToActivate.Count;
        }

        Log.JanitorStarted(_logger, taskCount);

        // Continues on the thread pool when the token is cancelled, rather than inside the caller's call to Cancel.
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using (cancellationToken.Register(static state => ((TaskCompletionSource)state!).TrySetResult(), stopped))
        {
            await stopped.Task.ConfigureAwait(false);
        }

        ICollection<ScheduledTask> tasks;
        lock (_sync)
        {
            _status = Status.Stopping;
            tasks = _scheduledTasks.Values;
        }

        var shutdowns = tasks.Select(task => task.ShutdownAsync()).ToArray();
        Log.JanitorStopping(_logger, tasks.Count);
        await Task.WhenAll(shutdowns).ConfigureAwait(false);

        lock (_sync)
        {
            _status = Status.Idle;
        }

        Log.JanitorStopped(_logger);
    }

    /// <inheritdoc />
    public async Task Pause(string taskName)
        => await GetTask(taskName).PauseAsync().ConfigureAwait(false);

    /// <inheritdoc />
    public async Task Resume(string taskName)
        => await GetTask(taskName).ResumeAsync().ConfigureAwait(false);

    /// <inheritdoc />
    public async Task Delete(string taskName)
        => await GetTask(taskName).DeleteAsync().ConfigureAwait(false);

    /// <inheritdoc />
    public async Task Start(string taskName)
        => await GetTask(taskName).StartAsync().ConfigureAwait(false);

    /// <inheritdoc />
    public async Task Stop(string taskName)
        => await GetTask(taskName).StopAsync().ConfigureAwait(false);

    /// <inheritdoc />
    public async Task Run(string taskName)
        => await GetTask(taskName).RunAsync().ConfigureAwait(false);

    /// <inheritdoc />
    public IJanitor Schedule(Action<ScheduledTaskBuilder> configureBuilder)
    {
        ArgumentNullException.ThrowIfNull(configureBuilder);
        var builder = new ScheduledTaskBuilder();
        configureBuilder(builder);
        var task = builder.Build(_scopeFactory, _timeProvider, _logger, OnTaskDeleted);

        ScheduledTask? replacedTask;
        lock (_sync)
        {
            _scheduledTasks.TryGetValue(task.Name, out replacedTask);
            _scheduledTasks[task.Name] = task;
            if (_status == Status.Running)
            {
                task.Activate();
            }
        }

        if (replacedTask is not null)
        {
            Log.TaskReplaced(_logger, task.Name);
            _ = replacedTask.DeleteAsync();
        }

        return this;
    }

    /// <inheritdoc />
    public IEnumerator<ScheduledTask> GetEnumerator() => _scheduledTasks.Values.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private ScheduledTask GetTask(string taskName)
    {
        ArgumentNullException.ThrowIfNull(taskName);
        return _scheduledTasks.TryGetValue(taskName, out var task)
            ? task
            : throw new KeyNotFoundException($"No task named '{taskName}' has been scheduled.");
    }

    // Only removes the entry if it is still this task, and not a task that replaced it.
    private void OnTaskDeleted(ScheduledTask task)
        => _scheduledTasks.TryRemove(new KeyValuePair<string, ScheduledTask>(task.Name, task));
}
