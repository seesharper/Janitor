using System.Collections.Concurrent;
using System.Diagnostics;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Janitor.Tests;

/// <summary>
/// Hosts a janitor that, by default, uses a fake clock so that tests decide when time passes.
/// </summary>
public sealed class JanitorFixture : IAsyncDisposable
{
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public static readonly DateTimeOffset StartTime = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(1);

    private readonly ServiceProvider _serviceProvider;
    private CancellationTokenSource? _janitorCts;
    private Task? _janitorRun;

    public JanitorFixture(bool start = true, bool useFakeTime = true, Action<IServiceCollection>? configureServices = null)
    {
        var services = new ServiceCollection();
        services.AddLogging(builder => builder.AddProvider(Logs).SetMinimumLevel(LogLevel.Debug));
        services.AddScoped<SampleDependency>();
        services.AddScoped<DisposableDependency>();
        if (useFakeTime)
        {
            services.AddSingleton<TimeProvider>(Time);
        }

        configureServices?.Invoke(services);
        services.AddJanitor();
        _serviceProvider = services.BuildServiceProvider();
        Janitor = _serviceProvider.GetRequiredService<IJanitor>();

        if (start)
        {
            StartJanitor();
        }
    }

    public FakeTimeProvider Time { get; } = new(StartTime);

    public LogCollector Logs { get; } = new();

    public IJanitor Janitor { get; }

    public ScheduledTask GetTask(string name) => Janitor.Single(task => task.Name == name);

    public void StartJanitor()
    {
        _janitorCts = new CancellationTokenSource();
        _janitorRun = Janitor.Start(_janitorCts.Token);
    }

    public async Task StopJanitor()
    {
        await _janitorCts!.CancelAsync();
        await _janitorRun!.WaitAsync(Timeout);
    }

    /// <summary>
    /// Adds a logging provider, in addition to the one that collects log entries.
    /// </summary>
    public static Action<IServiceCollection> WithLoggerProvider(ILoggerProvider provider)
        => services => services.AddLogging(builder => builder.AddProvider(provider));

    public IJanitor Schedule(string name, Delegate task, ISchedule? schedule = null, Delegate? stateHandler = null)
        => Janitor.Schedule(builder =>
        {
            builder
                .WithName(name)
                .WithSchedule(schedule ?? new IntervalSchedule(DefaultInterval))
                .WithScheduledTask(task);

            if (stateHandler is not null)
            {
                builder.WithStateHandler(stateHandler);
            }
        });

    /// <summary>
    /// Waits for the task to schedule an occurrence in the future and moves the clock to that occurrence.
    /// </summary>
    /// <returns>The occurrence the clock was moved to.</returns>
    public async Task<DateTime> AdvanceToNextOccurrence(string name)
    {
        var task = GetTask(name);
        DateTime? next = null;
        await Wait.Until(
            () => (next = task.NextOccurrence) > Time.GetUtcNow().UtcDateTime,
            $"task '{name}' to schedule its next occurrence");
        Time.SetUtcNow(next!.Value);
        return next.Value;
    }

    public async ValueTask DisposeAsync()
    {
        if (_janitorCts is { IsCancellationRequested: false })
        {
            await StopJanitor();
        }

        await _serviceProvider.DisposeAsync();

        // Invalid state transitions and other unexpected errors are logged as critical.
        Logs.Entries.Should().NotContain(entry => entry.Level == LogLevel.Critical);
    }
}

public static class Wait
{
    public static async Task Until(Func<bool> condition, string description)
    {
        var stopwatch = Stopwatch.StartNew();
        while (!condition())
        {
            if (stopwatch.Elapsed > JanitorFixture.Timeout)
            {
                throw new TimeoutException($"Timed out waiting for {description}.");
            }

            await Task.Delay(5);
        }
    }

    public static Task UntilState(this ScheduledTask task, TaskState state)
        => Until(() => task.State == state, $"task '{task.Name}' to be {state} (it is {task.State})");
}

public sealed class Counter
{
    private int _count;

    public int Count => Volatile.Read(ref _count);

    public void Increment() => Interlocked.Increment(ref _count);

    public Task WaitFor(int count) => Wait.Until(() => Count >= count, $"the count to reach {count} (it is {Count})");
}

/// <summary>
/// A state handler that records every state change.
/// </summary>
public sealed class StateRecorder
{
    private readonly ConcurrentQueue<(TaskState State, Exception? Exception)> _entries = new();

    public IReadOnlyList<(TaskState State, Exception? Exception)> Entries => _entries.ToArray();

    public IReadOnlyList<TaskState> States => _entries.Select(entry => entry.State).ToArray();

    public Task Handler(TaskState state, Exception? exception)
    {
        _entries.Enqueue((state, exception));
        return Task.CompletedTask;
    }

    public Task WaitForCount(int count) => Wait.Until(() => _entries.Count >= count, $"{count} state changes (got {string.Join(", ", States)})");
}

/// <summary>
/// A clock that can be turned back, which <see cref="FakeTimeProvider"/> doesn't allow. Timers are driven by <see cref="Time"/>.
/// </summary>
public sealed class AdjustableTimeProvider(FakeTimeProvider time) : TimeProvider
{
    private long _offsetTicks;

    public FakeTimeProvider Time { get; } = time;

    public TimeSpan Offset
    {
        get => TimeSpan.FromTicks(Interlocked.Read(ref _offsetTicks));
        set => Interlocked.Exchange(ref _offsetTicks, value.Ticks);
    }

    public override long TimestampFrequency => Time.TimestampFrequency;

    public override DateTimeOffset GetUtcNow() => Time.GetUtcNow() + Offset;

    public override long GetTimestamp() => Time.GetTimestamp();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        => Time.CreateTimer(callback, state, dueTime, period);
}

public sealed class IntervalSchedule(TimeSpan interval) : ISchedule
{
    public DateTime? GetNext(DateTime utcNow) => utcNow + interval;
}

public sealed class FixedSchedule(DateTime? next) : ISchedule
{
    public DateTime? GetNext(DateTime utcNow) => next;
}

public sealed class DelegateSchedule(Func<DateTime, DateTime?> getNext) : ISchedule
{
    public DateTime? GetNext(DateTime utcNow) => getNext(utcNow);
}

public sealed class ThrowingSchedule : ISchedule
{
    public DateTime? GetNext(DateTime utcNow) => throw new InvalidOperationException("Invalid cron expression");
}

public sealed class SampleDependency;

public sealed class DisposableDependency : IDisposable
{
    public bool IsDisposed { get; private set; }

    public void Dispose() => IsDisposed = true;
}
