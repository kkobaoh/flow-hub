using Microsoft.Extensions.Logging;

namespace FlowHub.Tests.Shared;

/// <summary>出したログの1件。</summary>
/// <param name="Category">出したもの（型の名前）。</param>
/// <param name="Message">値を埋めた文。</param>
internal sealed record LogEntry(LogLevel Level, string Category, string Message)
{
    /// <summary>添えた例外（なければ null）。</summary>
    public Exception? Exception { get; init; }
}

/// <summary>出したログを、出した順に覚える。別のスレッドからも出るので、ロックで守る。</summary>
internal sealed class RecordingLoggerProvider : ILoggerProvider
{
    private readonly Lock _lock = new();
    private readonly List<LogEntry> _entries = [];

    /// <summary>覚える一番低い重さ（既定は、すべて）。</summary>
    public LogLevel MinimumLevel { get; init; } = LogLevel.Trace;

    /// <summary>1件覚えるたびに呼ぶ。</summary>
    public Action<LogEntry>? OnRecorded { get; set; }

    /// <summary>覚えたログの、今の時点の写し（出した順）。</summary>
    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_lock)
            {
                return [.. _entries];
            }
        }
    }

    public ILogger CreateLogger(string categoryName) => new Recorder(this, categoryName);

    /// <summary>その型のロガー（ロガーを1つだけ受け取るものを試すとき）。</summary>
    public ILogger<T> LoggerOf<T>() => new Recorder<T>(this);

    public void Dispose()
    {
        // 持っているものがない
    }

    private void Add(LogEntry entry)
    {
        lock (_lock)
        {
            _entries.Add(entry);
        }

        OnRecorded?.Invoke(entry);
    }

    private class Recorder(RecordingLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= provider.MinimumLevel;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (IsEnabled(logLevel))
            {
                provider.Add(new LogEntry(logLevel, category, formatter(state, exception)) { Exception = exception });
            }
        }
    }

    private sealed class Recorder<T>(RecordingLoggerProvider provider) : Recorder(provider, typeof(T).FullName ?? typeof(T).Name), ILogger<T>;
}
