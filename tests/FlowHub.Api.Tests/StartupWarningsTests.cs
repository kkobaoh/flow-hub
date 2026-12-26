using FlowHub.Api.Composition;
using FlowHub.Api.Database;
using FlowHub.Gateway.Agv;
using FlowHub.HostLink.Contracts;
using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;
using FlowHub.Simulator;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>起動のときの知らせのテスト（DB を開かずに確かめる。組み立てを通した確かめは <c>FlowHubSystemTests</c> など）。</summary>
public sealed class StartupWarningsTests : IDisposable
{
    private static readonly CancellationToken Token = CancellationToken.None;

    private readonly INoticeBoard _notices = InMemoryNotices.Create(new FakeTimeProvider(new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero)));
    private readonly RecordingLoggerProvider _logs = new();
    private readonly ILoggerFactory _factory;
    private readonly StartupWarnings _warnings;

    public StartupWarningsTests()
    {
        _factory = LoggerFactory.Create(b => b.AddProvider(_logs));
        _warnings = new StartupWarnings(_notices, _factory.CreateLogger("test"));
    }

    public void Dispose() => _factory.Dispose();

    /// <summary>待つ時間の設定が、すべて誤っている。</summary>
    private static FlowHubSettings AllRejected() =>
        new(new DatabaseOptions(), new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions())
        {
            ExternalCallTimeout = TimeoutSetting.ExternalCall("0"),
            StationPickTimeout = TimeoutSetting.StationPick("0"),
            StationPickRetry = TimeoutSetting.StationPickRetry("0"),
            TransferOverdue = TimeoutSetting.TransferOverdue("0"),
            ReplenishmentOverdue = TimeoutSetting.ReplenishmentOverdue("0"),
            AgvContactLoss = TimeoutSetting.AgvContactLoss("0"),
            PlateAnswerTimeout = TimeoutSetting.PlateAnswer("0"),
            HostReportRetry = TimeoutSetting.HostReportRetry("0"),
            HostCheck = TimeoutSetting.HostCheck("0"),
            HostPrepositionGiveUp = TimeoutSetting.HostPrepositionGiveUp("0"),
            HostHoldLimit = TimeoutSetting.HostHoldLimit("0"),
            TrafficTimeoutSettings = [TimeoutSetting.PlanningImprovementBudget("0")],
        };

    [Theory]
    [InlineData(HostLinkMode.Integrated, false, 8)] // 上位とつながない：上位との連携の4つは使わない
    [InlineData(HostLinkMode.Integrated, true, 10)] // 報告の2つを使う
    [InlineData(HostLinkMode.Standard, false, 10)]
    [InlineData(HostLinkMode.Connected, false, 12)] // 先回りと、待たせる期限も使う
    public async Task 使う設定の誤りだけを1つずつログと管理者の画面に知らせる(HostLinkMode work, bool integratedWorkLinked, int expected)
    {
        await _warnings.SettingsAsync(AllRejected(), new HostLinkProfile(new HostLinkModes(work, HostLinkMode.Integrated), integratedWorkLinked), Token);

        Assert.Equal(expected, _notices.Recent.Count);
        Assert.Equal(expected, _notices.Recent.Select(n => n.Detail).Distinct().Count());
        Assert.All(_notices.Recent, n => Assert.Equal(("設定の誤り", NoticeAudience.Administrators), (n.Title.Japanese, n.Audience)));
        Assert.Equal(expected, _logs.Entries.Count(e => e.Level == LogLevel.Warning));
    }

    [Fact]
    public void 待つ時間の設定を足したら知らせる一覧にも入れる()
    {
        var settings = AllRejected();
        var all = typeof(FlowHubSettings).GetProperties().Where(p => p.PropertyType == typeof(TimeoutSetting)).Select(p => (TimeoutSetting)p.GetValue(settings)!);

        Assert.Empty(all.Except(settings.TimeoutSettings));
    }

    [Fact]
    public async Task 知らせることがなければ何も出さない()
    {
        var profile = new HostLinkProfile(new HostLinkModes(HostLinkMode.Connected, HostLinkMode.Integrated), integratedWorkLinked: false);
        var settings = new FlowHubSettings(new DatabaseOptions(), new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions());

        await _warnings.SettingsAsync(settings, profile, Token);
        await _warnings.LostOnRestartAsync([], Token);
        await _warnings.PlatesLostOnRestartAsync([], Token);
        await _warnings.ContainersLostOnRestartAsync([], Token);

        Assert.Empty(_notices.Recent);
        Assert.Empty(_logs.Entries);
    }

    [Fact]
    public async Task 片方にだけ登録されているAGVはどちらの側かを添えて知らせる()
    {
        await _warnings.AgvOnlyInTrafficAsync(new AgvSerialNumber("AG0001"), Token);
        await _warnings.AgvOnlyInDispatchingAsync(new AgvSerialNumber("AG0002"), Token);

        Assert.Contains(_notices.Recent, n => n.Detail.Japanese.StartsWith("AG0001 は走行の側にだけ", StringComparison.Ordinal));
        Assert.Contains(_notices.Recent, n => n.Detail.Japanese.StartsWith("AG0002 は配車の側にだけ", StringComparison.Ordinal));
        Assert.Contains(_logs.Entries, e => e.Message.StartsWith("AG0001 は 配車 に登録されていない", StringComparison.Ordinal));
        Assert.Contains(_logs.Entries, e => e.Message.StartsWith("AG0002 は 交通整理 に登録されていない", StringComparison.Ordinal));
    }
}
