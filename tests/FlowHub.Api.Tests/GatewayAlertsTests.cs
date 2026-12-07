using FlowHub.Notifications;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Tests;

/// <summary>
/// 外との窓口（FlowHub.Gateway）が受け付けなかったことを、ログに残し、画面のメッセージに残すテスト。
/// </summary>
public class GatewayAlertsTests
{
    private sealed record LogEntry(LogLevel Level, string Message);

    private sealed class RecordingLogger : ILogger<GatewayAlerts>
    {
        public List<LogEntry> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Entries.Add(new LogEntry(logLevel, formatter(state, exception)));
    }

    [Fact]
    public async Task 読めないAGVの通知を警告としてログに残し画面で知らせる()
    {
        var logger = new RecordingLogger();
        var board = InMemoryNotices.Create(TimeProvider.System);

        await new GatewayAlerts(logger, board).UnreadableAgvNotificationAsync(new AgvSerialNumber("AG0001"), """{ "type": "flying" }""", TestContext.Current.CancellationToken);

        var log = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("AG0001", log.Message, StringComparison.Ordinal);
        Assert.Contains("flying", log.Message, StringComparison.Ordinal);
        var notice = Assert.Single(board.Recent);
        Assert.Equal("AGV から読めない通知が届きました", notice.Title);
        Assert.Contains("AG0001", notice.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 長い中身はログに先頭だけ残す()
    {
        var logger = new RecordingLogger();

        await new GatewayAlerts(logger, InMemoryNotices.Create(TimeProvider.System))
            .UnreadableAgvNotificationAsync(new AgvSerialNumber("AG0001"), new string('x', 2000), TestContext.Current.CancellationToken);

        Assert.True(Assert.Single(logger.Entries).Message.Length < 1000);
    }
}
