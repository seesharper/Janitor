using FluentAssertions;
using Microsoft.Extensions.Logging;

namespace Janitor.Tests;

public class SafeLoggerTests
{
    [Fact]
    public void ShouldForwardToLogger()
    {
        var innerLogger = new BrokenLogger();
        var logger = new SafeLogger(innerLogger);

        logger.BeginScope("Scope").Should().BeSameAs(innerLogger.Scope);
        logger.IsEnabled(LogLevel.Warning).Should().BeTrue();
        logger.IsEnabled(LogLevel.Debug).Should().BeFalse();
        innerLogger.ScopeState.Should().Be("Scope");
    }

    [Fact]
    public void ShouldSwallowExceptionsFromLogger()
    {
        var innerLogger = new BrokenLogger();
        var logger = new SafeLogger(innerLogger);

        logger.Invoking(l => l.LogWarning("Message")).Should().NotThrow();

        innerLogger.LogCount.Should().Be(1);
    }

    private sealed class BrokenLogger : ILogger
    {
        public IDisposable Scope { get; } = new NoopDisposable();

        public object? ScopeState { get; private set; }

        public int LogCount { get; private set; }

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            ScopeState = state;
            return Scope;
        }

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            LogCount++;
            throw new InvalidOperationException("The logger is broken.");
        }
    }

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
