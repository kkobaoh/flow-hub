using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 充電しているかの見分け方（docs/domain.md「充電しているかの見分け方」）のテスト。
/// </summary>
/// <remarks>C（充電ピンのある待機パネル）→(180度) M →(180度) S の通路。</remarks>
public class ChargingStatusTests
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Grace = TimeSpan.FromSeconds(30);

    /// <summary>時刻を手で進められ、タイマーも、進めた時刻に合わせて動く。</summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        private readonly List<ManualTimer> _timers = [];

        public DateTimeOffset Now { get; private set; } = Start;

        public override DateTimeOffset GetUtcNow() => Now;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new ManualTimer(this, callback, state);
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        public void Advance(TimeSpan by)
        {
            Now += by;
            foreach (var timer in _timers.ToArray())
            {
                timer.FireIfDue();
            }
        }

        private sealed class ManualTimer(ManualTimeProvider clock, TimerCallback callback, object? state) : ITimer
        {
            private DateTimeOffset? _due;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                _due = dueTime == Timeout.InfiniteTimeSpan ? null : clock.Now + dueTime;
                return true;
            }

            public void FireIfDue()
            {
                if (_due is { } due && clock.Now >= due)
                {
                    _due = null;
                    callback(state);
                }
            }

            public void Dispose() => _due = null;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class RecordingPublisher : IEventPublisher
    {
        private readonly Lock _lock = new();
        private readonly List<IIntegrationEvent> _published = [];

        public IReadOnlyList<AgvChargingFailed> Failed
        {
            get
            {
                lock (_lock)
                {
                    return [.. _published.OfType<AgvChargingFailed>()];
                }
            }
        }

        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent
        {
            lock (_lock)
            {
                _published.Add(integrationEvent);
            }

            return Task.CompletedTask;
        }
    }

    private static async Task<(TrafficService Service, ManualTimeProvider Clock, RecordingPublisher Events)> ReadyAsync(string at)
    {
        var store = InMemoryMap.Create();
        store.Publish(MapSnapshot.Create(
            [
                new Panel(new PanelId("C"), PanelType.Standby, HasChargingPin: true),
                new Panel(new PanelId("M"), PanelType.Normal, HasChargingPin: false),
                new Panel(new PanelId("S"), PanelType.Normal, HasChargingPin: false),
            ],
            [
                new Connection(new PanelId("C"), new PanelId("M"), 800, new Heading(180), OneWay: false),
                new Connection(new PanelId("M"), new PanelId("S"), 800, new Heading(180), OneWay: false),
            ]).Snapshot!);
        var clock = new ManualTimeProvider();
        var events = new RecordingPublisher();
        var service = TrafficFactory.Create(store, events, clock, planning: new TrafficPlanningOptions { ChargeStartGrace = Grace });
        service.RegisterAgv(Agv, new MotionProfile(500, 250, 90));
        await service.ResetPositionAsync(Agv, new Pose(at, at == "C" ? 0 : 180), None);
        await service.HandleCommandRequestAsync(Agv, -1, None);
        await service.HandlePositionResetCompletedAsync(Agv, 1, None);
        return (service, clock, events);
    }

    [Theory]
    [InlineData(AgvChargingReport.NotReported, 50, 60, AgvChargingStatus.Unknown)] // 改修前の AGV は、わからない
    [InlineData(AgvChargingReport.Charging, 50, null, AgvChargingStatus.Charging)]
    [InlineData(AgvChargingReport.NotCharging, 50, null, AgvChargingStatus.NotCharging)] // 充電ピンのあるパネルに止まっていない
    [InlineData(AgvChargingReport.NotCharging, 50, 29, AgvChargingStatus.NotCharging)] // 止まってから、まだ決まった時間がたっていない
    [InlineData(AgvChargingReport.NotCharging, 50, 30, AgvChargingStatus.Failed)] // ちょうど決まった時間
    [InlineData(AgvChargingReport.NotCharging, 100, 60, AgvChargingStatus.NotCharging)] // 満充電で止まっているのは正しい
    public void 充電ピンのあるパネルに止まって決まった時間たっても充電していなければ充電できていない(
        AgvChargingReport report, int battery, int? parkedSeconds, AgvChargingStatus expected)
    {
        var parked = parkedSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : (TimeSpan?)null;

        Assert.Equal(expected, ChargingJudge.Judge(report, battery, parked, Grace));
    }

    [Fact]
    public async Task 充電ピンのあるパネルで充電が始まらなければ決まった時間のあとに充電できていないにして1回だけ知らせる()
    {
        var (service, clock, events) = await ReadyAsync("C");
        await service.HandleBatteryChangedAsync(Agv, 50, AgvChargingReport.NotCharging, None);

        clock.Advance(TimeSpan.FromSeconds(29));
        Assert.Equal(AgvChargingStatus.NotCharging, service.GetAgv(Agv).Charging);
        Assert.Empty(events.Failed);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(SpinWait.SpinUntil(() => events.Failed.Count > 0, TimeSpan.FromSeconds(5)));
        Assert.Equal(AgvChargingStatus.Failed, service.GetAgv(Agv).Charging);
        var failed = Assert.Single(events.Failed);
        Assert.Equal((Agv, new PanelId("C")), (failed.Agv, failed.Panel));

        // 同じ残量の知らせがまた来ても、もう一度は知らせない
        await service.HandleBatteryChangedAsync(Agv, 49, AgvChargingReport.NotCharging, None);
        Assert.Single(events.Failed);
    }

    [Fact]
    public async Task 充電していると知らせたら解け止まったまま充電しなくなったらすぐにまた知らせる()
    {
        var (service, clock, events) = await ReadyAsync("C");
        await service.HandleBatteryChangedAsync(Agv, 50, AgvChargingReport.NotCharging, None);
        clock.Advance(Grace);
        Assert.True(SpinWait.SpinUntil(() => events.Failed.Count > 0, TimeSpan.FromSeconds(5)));

        await service.HandleBatteryChangedAsync(Agv, 51, AgvChargingReport.Charging, None);
        Assert.Equal(AgvChargingStatus.Charging, service.GetAgv(Agv).Charging);

        // 止まってから決まった時間はたっているので、すぐに充電できていないにする
        await service.HandleBatteryChangedAsync(Agv, 51, AgvChargingReport.NotCharging, None);
        Assert.Equal(AgvChargingStatus.Failed, service.GetAgv(Agv).Charging);
        Assert.Equal(2, events.Failed.Count);
    }

    [Fact]
    public async Task 充電ピンのないパネルと改修前のAGVでは充電できていないにしない()
    {
        var (normal, normalClock, normalEvents) = await ReadyAsync("M");
        await normal.HandleBatteryChangedAsync(Agv, 50, AgvChargingReport.NotCharging, None);
        var (old, oldClock, oldEvents) = await ReadyAsync("C");
        await old.HandleBatteryChangedAsync(Agv, 50, AgvChargingReport.NotReported, None);

        normalClock.Advance(TimeSpan.FromMinutes(5));
        oldClock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(AgvChargingStatus.NotCharging, normal.GetAgv(Agv).Charging);
        Assert.Equal(AgvChargingStatus.Unknown, old.GetAgv(Agv).Charging);
        Assert.Empty(normalEvents.Failed);
        Assert.Empty(oldEvents.Failed);
    }

    [Fact]
    public async Task 充電ピンのあるパネルを離れたら止まっていた時間は数え直す()
    {
        var (service, clock, events) = await ReadyAsync("C");
        await service.HandleBatteryChangedAsync(Agv, 50, AgvChargingReport.NotCharging, None);
        clock.Advance(TimeSpan.FromSeconds(20));

        await service.MoveAgvAsync(Agv, new PanelId("M"), MoveDeadline.None, "move-1", None); // 走り出す
        clock.Advance(TimeSpan.FromSeconds(20));

        Assert.Equal(AgvChargingStatus.NotCharging, service.GetAgv(Agv).Charging);
        Assert.Empty(events.Failed);
    }
}
