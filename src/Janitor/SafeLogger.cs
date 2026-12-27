using Microsoft.Extensions.Logging;

namespace Janitor;

/// <summary>
/// Wraps a logger and swallows exceptions thrown while logging.
/// </summary>
/// <remarks>
/// <c>Microsoft.Extensions.Logging</c> rethrows exceptions thrown by logging providers. Logging happens
/// in the middle of state changes, and a failing provider must not leave a task half way through one.
/// </remarks>
internal sealed class SafeLogger(ILogger logger) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull
        => logger.BeginScope(state);

    public bool IsEnabled(LogLevel logLevel) => logger.IsEnabled(logLevel);

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        try
        {
            logger.Log(logLevel, eventId, state, exception, formatter);
        }
        catch
        {
            // Logging is best effort.
        }
    }
}
