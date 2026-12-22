using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Observability;

/// <summary>
/// ログを、JSON の1行ずつファイルに書く口（P3。2026-12-21）。設定の名前は <c>File</c>（<c>Logging:File:LogLevel</c> で絞れる）。
/// ログを出した側は待たせず、ためた行を1つの係がまとめてファイルに書く。
/// ためられる数を超えたら、その行は捨て、捨てた数を次に書くときに1行で知らせる（だんまりをしない）。
/// </summary>
[ProviderAlias("File")]
internal sealed class JsonFileLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    /// <summary>ためられる行の数（推奨で決定。2026-12-21。覆せます）。</summary>
    public const int Capacity = 10_000;

    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _timeProvider;
    private readonly RollingLogFile _file;
    private readonly Channel<(string Line, DateTimeOffset At)> _lines;
    private readonly Task _writing;
    private IExternalScopeProvider _scopes = new LoggerExternalScopeProvider();
    private long _dropped;
    private bool _failing;

    public JsonFileLoggerProvider(FileLogSettings settings, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _timeProvider = timeProvider;
        _file = new RollingLogFile(settings, timeProvider.LocalTimeZone);
        _lines = Channel.CreateBounded<(string, DateTimeOffset)>(
            new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true },
            _ => Interlocked.Increment(ref _dropped));
        _writing = Task.Run(WriteLoopAsync);
    }

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void SetScopeProvider(IExternalScopeProvider scopeProvider) =>
        _scopes = scopeProvider ?? throw new ArgumentNullException(nameof(scopeProvider));

    /// <summary>ためた行をすべて書いてから止める。</summary>
    public void Dispose()
    {
        _lines.Writer.TryComplete();
        if (!_writing.Wait(StopTimeout))
        {
            Console.Error.WriteLine("FlowHub: ログをファイルに書き終える前に止めました。");
        }
    }

    private void Enqueue(JsonLogEntry entry) =>
        _lines.Writer.TryWrite((JsonLogLine.Format(entry), entry.Timestamp));

    private async Task WriteLoopAsync()
    {
        try
        {
            while (await _lines.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (_lines.Reader.TryRead(out var item))
                {
                    WriteDroppedNotice(item.At);
                    Write(item.Line, item.At);
                }
                Flush();
            }
        }
        finally
        {
            _file.Dispose();
        }
    }

    private void WriteDroppedNotice(DateTimeOffset at)
    {
        var dropped = Interlocked.Exchange(ref _dropped, 0);
        if (dropped == 0)
        {
            return;
        }

        Write(JsonLogLine.Format(new JsonLogEntry(
            at, LogLevel.Warning, typeof(JsonFileLoggerProvider).FullName!, default,
            $"ログが多すぎて、{dropped} 件をファイルに書かずに捨てました。",
            null, [new("DroppedCount", dropped)])), at);
    }

    private void Write(string line, DateTimeOffset at) => Guard(() => _file.Write(line, at));

    private void Flush() => Guard(_file.Flush);

    /// <summary>
    /// ファイルに書けない（ディスクがいっぱい、権限がないなど）ときは、ほかのログの口（標準エラー）に知らせ、次の行から書き直す。
    /// ログが書けなくても、システムは止めない。
    /// </summary>
    private void Guard(Action action)
    {
        try
        {
            action();
            _failing = false;
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            if (!_failing)
            {
                Console.Error.WriteLine($"FlowHub: ログをファイルに書けません。{failure.Message}");
            }
            _failing = true;
        }
    }

    private sealed class Logger(JsonFileLoggerProvider provider, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => provider._scopes.Push(state);

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            if (!IsEnabled(logLevel))
            {
                return;
            }

            var properties = new List<KeyValuePair<string, object?>>();
            provider._scopes.ForEachScope(static (scope, list) => AddScope(scope, list), properties);
            if (state is IEnumerable<KeyValuePair<string, object?>> values)
            {
                properties.AddRange(values.Where(value => value.Key != "{OriginalFormat}"));
            }

            provider.Enqueue(new JsonLogEntry(
                provider._timeProvider.GetLocalNow(), logLevel, category, eventId, formatter(state, exception), exception, properties));
        }

        private static void AddScope(object? scope, List<KeyValuePair<string, object?>> properties)
        {
            switch (scope)
            {
                case null:
                    break;
                case IEnumerable<KeyValuePair<string, object?>> values:
                    properties.AddRange(values.Where(value => value.Key != "{OriginalFormat}"));
                    break;
                default:
                    properties.Add(new("Scope", scope.ToString()));
                    break;
            }
        }
    }
}
