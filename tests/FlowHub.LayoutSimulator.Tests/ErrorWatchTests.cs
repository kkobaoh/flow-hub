using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>システムが出したエラーのログを見張ること（後始末の失敗などは、例外にならずログにだけ出る）のテスト。</summary>
public sealed class ErrorWatchTests
{
    [Fact]
    public void エラーのログを出すと最初の1件を覚える()
    {
        var watch = new ErrorWatch();
        using var loggers = new WatchingLoggerFactory(NullLoggerFactory.Instance, watch);
        var logger = loggers.CreateLogger("FlowHub.Test");

        logger.Log(LogLevel.Warning, default, "警告", null, (state, _) => state);
        Assert.IsType<NoFailure>(watch.First);

        logger.Log(LogLevel.Error, default, "失敗 1", new InvalidOperationException("壊れた"), (state, _) => state);
        logger.Log(LogLevel.Critical, default, "もっと失敗", null, (state, _) => state);

        var failure = Assert.IsType<LoggedFailure>(watch.First);
        Assert.Equal("FlowHub.Test：失敗 1（InvalidOperationException：壊れた）", failure.Reason);
    }

    [Fact]
    public void もとのログの出し先にもそのまま出す()
    {
        var inner = new RecordingFactory();
        using var loggers = new WatchingLoggerFactory(inner, new ErrorWatch());

        loggers.CreateLogger("FlowHub.Test").Log(LogLevel.Information, default, "知らせ", null, (state, _) => state);

        Assert.Equal(["FlowHub.Test:Information:知らせ"], inner.Lines);
    }

    private sealed class RecordingFactory : ILoggerFactory
    {
        public List<string> Lines { get; } = [];

        public void AddProvider(ILoggerProvider provider)
        {
        }

        public ILogger CreateLogger(string categoryName) => new Recorder(categoryName, Lines);

        public void Dispose()
        {
        }

        private sealed class Recorder(string category, List<string> lines) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                lines.Add($"{category}:{logLevel}:{formatter(state, exception)}");
        }
    }
}
