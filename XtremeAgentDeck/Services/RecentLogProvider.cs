namespace XtremeAgentDeck.Services;

/// <summary>Keeps the app's last log lines in memory (<see cref="RecentLog.Shared"/>), for reports of problems.</summary>
public sealed class RecentLogProvider(RecentLog log) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new Logger(log, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(RecentLog log, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var text = formatter(state, exception);
            if (exception is not null)
            {
                text += $" ({exception.GetType().Name}: {exception.Message})";
            }

            log.Add($"{DateTimeOffset.Now:HH:mm:ss} {logLevel} {category}: {text}");
        }
    }
}
