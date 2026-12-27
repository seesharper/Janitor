using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Janitor.Tests;

public sealed record LogEntry(LogLevel Level, string Message, Exception? Exception);

/// <summary>
/// Collects log entries in memory. Safe to use from multiple threads.
/// </summary>
public sealed class LogCollector : ILoggerProvider
{
    private readonly ConcurrentQueue<LogEntry> _entries = new();

    public IReadOnlyList<LogEntry> Entries => _entries.ToArray();

    public IReadOnlyList<string> Messages => _entries.Select(entry => entry.Message).ToArray();

    public Task WaitForMessage(string text)
        => Wait.Until(() => Messages.Any(message => message.Contains(text, StringComparison.Ordinal)), $"a log message containing \"{text}\"");

    public ILogger CreateLogger(string categoryName) => new Logger(_entries);

    public void Dispose()
    {
    }

    private sealed class Logger(ConcurrentQueue<LogEntry> entries) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => entries.Enqueue(new LogEntry(logLevel, formatter(state, exception), exception));
    }
}

/// <summary>
/// Blocks the thread that writes the first log entry matching a condition, until <see cref="Release"/> is called.
/// Used to hold up the command loop of a task at a specific point.
/// </summary>
public sealed class BlockingLoggerProvider(Func<string, bool> blockOn) : ILoggerProvider
{
    private readonly ManualResetEventSlim _released = new();
    private int _hasBlocked;

    /// <summary>
    /// Gets a task that completes when a thread has been blocked.
    /// </summary>
    public TaskCompletionSource Blocked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => _released.Set();

    public ILogger CreateLogger(string categoryName) => new Logger(this);

    // Never leave a thread blocked, even if a test fails before releasing it.
    public void Dispose() => _released.Set();

    private void OnLog(string message)
    {
        if (blockOn(message) && Interlocked.Exchange(ref _hasBlocked, 1) == 0)
        {
            Blocked.TrySetResult();
            _released.Wait(JanitorFixture.Timeout);
        }
    }

    private sealed class Logger(BlockingLoggerProvider provider) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => provider.OnLog(formatter(state, exception));
    }
}

/// <summary>
/// A logging provider that always throws.
/// </summary>
public sealed class ThrowingLoggerProvider : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Logger();

    public void Dispose()
    {
    }

    private sealed class Logger : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => throw new InvalidOperationException("The logging provider is broken.");
    }
}
