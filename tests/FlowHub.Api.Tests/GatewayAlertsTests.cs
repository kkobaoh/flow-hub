using FlowHub.Notifications;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Tests;

/// <summary>
/// 外との窓口（FlowHub.Gateway）が受け付けなかったことを、ログに残し、画面のメッセージに残すテスト。
/// </summary>
public class GatewayAlertsTests
{
    [Fact]
    public async Task 読めないAGVの通知を警告としてログに残し画面で知らせる()
    {
        using var logs = new RecordingLoggerProvider();
        var board = InMemoryNotices.Create(TimeProvider.System);

        await new GatewayAlerts(logs.LoggerOf<GatewayAlerts>(), board, TimeProvider.System).UnreadableAgvNotificationAsync(new AgvSerialNumber("AG0001"), """{ "type": "flying" }""", TestContext.Current.CancellationToken);

        var log = Assert.Single(logs.Entries);
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("AG0001", log.Message, StringComparison.Ordinal);
        Assert.Contains("flying", log.Message, StringComparison.Ordinal);
        var notice = Assert.Single(board.Recent);
        Assert.Equal("AGV から読めない通知が届きました", notice.Title.Japanese);
        Assert.Contains("AG0001", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 長い中身はログに先頭だけ残す()
    {
        using var logs = new RecordingLoggerProvider();

        await new GatewayAlerts(logs.LoggerOf<GatewayAlerts>(), InMemoryNotices.Create(TimeProvider.System), TimeProvider.System)
            .UnreadableAgvNotificationAsync(new AgvSerialNumber("AG0001"), new string('x', 2000), TestContext.Current.CancellationToken);

        Assert.True(Assert.Single(logs.Entries).Message.Length < 1000);
    }

    [Fact]
    public async Task 上位からの読めない頼みを警告としてログに残し画面で知らせる()
    {
        using var logs = new RecordingLoggerProvider();
        var board = InMemoryNotices.Create(TimeProvider.System);

        await new GatewayAlerts(logs.LoggerOf<GatewayAlerts>(), board, TimeProvider.System)
            .UnreadableHostRequestAsync("POST /host/works/transports", """{ "commandId": 5 }""" + new string('x', 2000), TestContext.Current.CancellationToken);

        var log = Assert.Single(logs.Entries);
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("POST /host/works/transports", log.Message, StringComparison.Ordinal);
        Assert.Contains("commandId", log.Message, StringComparison.Ordinal);
        Assert.True(log.Message.Length < 1000); // 長い中身は、先頭だけ
        var notice = Assert.Single(board.Recent);
        Assert.Equal("上位システムから読めない頼みが届きました", notice.Title.Japanese);
        Assert.Contains("POST /host/works/transports", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 上位の窓口のキーが合わない頼みを警告としてログに残し画面で知らせる()
    {
        using var logs = new RecordingLoggerProvider();
        var board = InMemoryNotices.Create(TimeProvider.System);

        await new GatewayAlerts(logs.LoggerOf<GatewayAlerts>(), board, TimeProvider.System).HostKeyRejectedAsync("GET /host/agvs", TestContext.Current.CancellationToken);

        var log = Assert.Single(logs.Entries);
        Assert.Equal(LogLevel.Warning, log.Level);
        Assert.Contains("GET /host/agvs", log.Message, StringComparison.Ordinal);
        var notice = Assert.Single(board.Recent);
        Assert.Equal("上位システムからの頼みを、キーが合わないので断りました", notice.Title.Japanese);
        Assert.Contains("HostLink:ApiKey", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 上位が前のキーを使っていることは1日に1回だけ知らせる()
    {
        using var logs = new RecordingLoggerProvider();
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero));
        var board = InMemoryNotices.Create(time);
        var alerts = new GatewayAlerts(logs.LoggerOf<GatewayAlerts>(), board, time);

        await alerts.HostPreviousKeyUsedAsync("GET /host/agvs", TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromDays(1) - TimeSpan.FromSeconds(1));
        await alerts.HostPreviousKeyUsedAsync("GET /host/agvs", TestContext.Current.CancellationToken);
        Assert.Single(logs.Entries);
        Assert.Contains("HostLink:PreviousApiKey", Assert.Single(board.Recent).Detail.Japanese, StringComparison.Ordinal);

        time.Advance(TimeSpan.FromSeconds(1));
        await alerts.HostPreviousKeyUsedAsync("GET /host/agvs", TestContext.Current.CancellationToken);
        Assert.Equal(2, board.Recent.Count);
    }

    [Fact]
    public async Task キーが合わない頼みが続いてもログには毎回残し画面のメッセージは1分に1回にする()
    {
        using var logs = new RecordingLoggerProvider();
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 14, 9, 0, 0, TimeSpan.Zero));
        var board = InMemoryNotices.Create(time);
        var alerts = new GatewayAlerts(logs.LoggerOf<GatewayAlerts>(), board, time);

        await alerts.HostKeyRejectedAsync("GET /host/agvs", TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(59));
        await alerts.HostKeyRejectedAsync("GET /host/status", TestContext.Current.CancellationToken);
        Assert.Equal(2, logs.Entries.Count);
        Assert.Single(board.Recent); // 続けて届いても、ほかのメッセージを押し流さない

        time.Advance(TimeSpan.FromSeconds(1));
        await alerts.HostKeyRejectedAsync("GET /host/status", TestContext.Current.CancellationToken);

        Assert.Equal(3, logs.Entries.Count);
        Assert.Equal(2, board.Recent.Count);
        Assert.Contains("この1分に、ほかに 1 件", board.Recent[0].Detail.Japanese, StringComparison.Ordinal); // 知らせなかったぶんの件数を添える
    }
}
