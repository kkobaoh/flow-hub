using Microsoft.Extensions.Logging;

namespace FlowHub.LayoutSimulator;

/// <summary>システムが、エラーのログを出したか。</summary>
internal abstract record LoggedOutcome;

/// <summary>エラーのログは出ていない。</summary>
internal sealed record NoFailure : LoggedOutcome;

/// <summary>エラーのログが出た（最初の1件）。</summary>
/// <param name="Reason">ログの分類と文（例外があれば、その種類と文も）。</param>
internal sealed record LoggedFailure(string Reason) : LoggedOutcome;

/// <summary>
/// システムが出したエラーのログ（エラーより上）を見張る。後始末（イベントを届ける）の失敗などは、本番では例外を外へ出さず、
/// ログと画面で知らせるだけなので、この道具は、エラーのログが出たら、その案を流すのをやめる（気づかないまま数字を出さないため）。
/// </summary>
/// <param name="alerts">流し続けてよい、人への知らせとしてのエラーのログの分類。数だけ数える（長時間の負荷試験で使う。失敗ではなく、現場を見てほしいという知らせ）。</param>
internal sealed class ErrorWatch(params IReadOnlyList<string> alerts)
{
    private readonly Lock _lock = new();
    private LoggedOutcome _first = new NoFailure();
    private int _alertCount;

    /// <summary>最初に出たエラーのログ。出ていなければ <see cref="NoFailure"/>。</summary>
    public LoggedOutcome First
    {
        get
        {
            lock (_lock)
            {
                return _first;
            }
        }
    }

    /// <summary>流し続けてよい知らせの数。</summary>
    public int AlertCount
    {
        get
        {
            lock (_lock)
            {
                return _alertCount;
            }
        }
    }

    /// <summary>エラーのログが出た。最初の1件だけを覚える（通知は別のスレッドからも来る）。流し続けてよい知らせなら、数だけ数える。</summary>
    public void Record(string category, string message)
    {
        lock (_lock)
        {
            if (alerts.Contains(category, StringComparer.Ordinal))
            {
                _alertCount++;
            }
            else if (_first is NoFailure)
            {
                _first = new LoggedFailure($"{category}：{message}");
            }
        }
    }
}

/// <summary>ログを、もとの出し先にそのまま出しながら、エラーのログを <see cref="ErrorWatch"/> に知らせる。</summary>
internal sealed class WatchingLoggerFactory(ILoggerFactory inner, ErrorWatch watch) : ILoggerFactory
{
    public void AddProvider(ILoggerProvider provider) => inner.AddProvider(provider);

    public ILogger CreateLogger(string categoryName) => new WatchingLogger(inner.CreateLogger(categoryName), categoryName, watch);

    /// <summary>もとの出し先は、作った側が片付ける。</summary>
    public void Dispose()
    {
    }

    private sealed class WatchingLogger(ILogger inner, string category, ErrorWatch watch) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => inner.BeginScope(state);

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Error || inner.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (logLevel >= LogLevel.Error && logLevel != LogLevel.None)
            {
                var message = formatter(state, exception);
                watch.Record(category, exception is null ? message : $"{message}（{exception.GetType().Name}：{exception.Message}）");
            }

            if (inner.IsEnabled(logLevel))
            {
                inner.Log(logLevel, eventId, state, exception, formatter);
            }
        }
    }
}
