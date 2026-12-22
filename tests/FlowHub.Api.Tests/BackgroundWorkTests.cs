using FlowHub.Api.Composition;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Application;
using FlowHub.Equipment.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.PathPlanning;
using FlowHub.HostLink.Contracts;
using FlowHub.Routing;
using FlowHub.Simulator;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>
/// 裏で動く処理に、後始末と失敗の知らせがつながっていることのテスト。つなぎ忘れると、イベントが次の操作まで届かず、失敗もだれにも知らされない。
/// </summary>
/// <remarks>
/// 交通整理・配車・消耗品の管理は本物を使い、決めた種類のイベントの公開だけを失敗させて、裏の処理を失敗させる。
/// マップは S（搬送元）← A → D（搬送先）。
/// </remarks>
public sealed class BackgroundWorkTests : IDisposable
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken Token = CancellationToken.None;

    private readonly FakeTimeProvider _time = new(Start);
    private readonly SwitchablePublisher _events = new();
    private readonly TrafficService _traffic;
    private readonly DispatchingService _dispatching;
    private readonly ConsumablesService _consumables;
    private readonly List<string> _timerFailures = [];
    private readonly List<string> _assignmentFailures = [];
    private int _afterWork;

    public BackgroundWorkTests()
    {
        var map = InMemoryMap.Create();
        map.Publish(MapSnapshot.Create(
            [new Panel(new PanelId("A"), PanelType.Normal, false), new Panel(new PanelId("S"), PanelType.Transfer, false), new Panel(new PanelId("D"), PanelType.Transfer, false)],
            [
                new Connection(new PanelId("A"), new PanelId("S"), 800, new Heading(270), OneWay: false),
                new Connection(new PanelId("A"), new PanelId("D"), 800, new Heading(90), OneWay: false),
            ]).Snapshot!);
        _traffic = new TrafficService(map, map, _events, _time, new RoutePlanner(), new PrioritizedPlanner(_time), planning: new TrafficPlanningOptions { ContactLossAfter = TimeSpan.FromMinutes(30) });
        _dispatching = new DispatchingService(_traffic, map, _events, _time) { TransferOverdueAfter = TimeSpan.FromMinutes(5) };
        DispatchingSubscriptions.Register(_events.Inner.Subscriptions, _dispatching);
        using var partners = SimulatedPartners.Create(new SimulatorOptions(), _time, NullLoggerFactory.Instance, HostLinkMode.Integrated);
        _consumables = new ConsumablesService(_dispatching, new TransferDesk(partners.Transfers, _events, _time), partners.Stations, partners.Upstream, _events, _time)
        {
            ReplenishmentOverdueAfter = TimeSpan.FromMinutes(10),
        };

        new BackgroundWork(
            _ => { Interlocked.Increment(ref _afterWork); return Task.CompletedTask; },
            (work, _) => { _timerFailures.Add(work); return Task.CompletedTask; },
            (work, _) => { _assignmentFailures.Add(work); return Task.CompletedTask; })
            .AttachTo(_traffic, _dispatching, _consumables, hostReporting: null, new WorkHostLinkPart.NotLinked(), new ConsumableHostLinkPart.NotLinked());
    }

    public void Dispose()
    {
        _consumables.Dispose();
        _dispatching.Dispose();
        _traffic.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task 交通整理のタイマーのあとに後始末をし失敗したら知らせる(bool fails)
    {
        await ReadyAgvAsync();
        _events.FailOn = fails ? typeof(AgvContactLost) : null;

        _time.Advance(TimeSpan.FromMinutes(30));
        await _traffic.WhenTimersIdleAsync();

        Assert.Equal(1, _afterWork);
        Assert.Equal(fails ? 1 : 0, _timerFailures.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task 配車のタイマーのあとに後始末をし失敗したら知らせる(bool fails)
    {
        await ReadyAgvAsync();
        await _dispatching.RequestTransportAsync(Order(), Token);
        await DriveUntilTransferringAsync();
        _events.FailOn = fails ? typeof(TransferOverdue) : null;

        _time.Advance(TimeSpan.FromMinutes(5));
        await _dispatching.WhenTimersIdleAsync();

        Assert.Equal(fails ? 0 : 1, _afterWork);
        Assert.Equal(fails ? 1 : 0, _timerFailures.Count);
    }

    [Fact]
    public async Task 搬送を受け付けたあとの割り当ての失敗を知らせる()
    {
        await ReadyAgvAsync();
        _events.FailOn = typeof(TransportAssigned);

        await _dispatching.RequestTransportAsync(Order(), Token);

        Assert.Single(_assignmentFailures);
        Assert.Empty(_timerFailures);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task 消耗品の管理のタイマーのあとに後始末をし失敗したら知らせる(bool fails)
    {
        _consumables.RegisterProcessType(new ProcessTypeId("drill-9"));
        _consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, new ProcessTypeId("drill-9"), new CarrierCarriage(new CarrierTypeId("X"), 2)));
        _consumables.RegisterVariety(new VarietyId("V-9"), ConsumableKind.GrinderWheel);
        await _consumables.RequestReplenishmentAsync(new VarietyId("V-9"), 2, Token);
        _events.FailOn = fails ? typeof(ReplenishmentOverdue) : null;

        _time.Advance(TimeSpan.FromMinutes(10));
        await _consumables.WhenTimersIdleAsync();

        Assert.Equal(1, _afterWork);
        Assert.Equal(fails ? 1 : 0, _timerFailures.Count);
    }

    private static TransportOrder Order() => new(
        "test", ["T-1"], new PanelId("S"), "station:ST0001", new PanelId("D"), "device:DR0001", new CarrierTypeId("X"), TransportPriority.Rank(1), Start.AddHours(1));

    /// <summary>A にいる、充電の済んだ AGV を1台用意し、運転をスタートする。</summary>
    private async Task ReadyAgvAsync()
    {
        _traffic.RegisterAgv(Agv, new AgvMotion(500, 250, 90));
        _dispatching.RegisterAgv(Agv, new CarrierTypeId("X"), goChargeBelowPercent: 20, resumeAtPercent: 80);
        await _traffic.ResetPositionAsync(Agv, new KnownAgvPosition(new PanelId("A"), new Heading(270)), Token);
        await WorkOnceAsync();
        await new AgvLink(_traffic).ReportAsync(Agv, new AgvBatteryReport(100), Token);
        await _events.Inner.FlushAsync(Token);
        await _dispatching.StartAsync(Token);
    }

    private async Task DriveUntilTransferringAsync()
    {
        for (var turn = 0; turn < 20 && _dispatching.ListAssignments().Single().Stage != AssignedTransportStage.TransferringAtSource; turn++)
        {
            await WorkOnceAsync();
        }

        Assert.Equal(AssignedTransportStage.TransferringAtSource, _dispatching.ListAssignments().Single().Stage);
    }

    private long _received = -1;

    /// <summary>AGV がコマンドを取りに来て、すぐに終え、起きたことを届ける。</summary>
    private async Task WorkOnceAsync()
    {
        var link = new AgvLink(_traffic);
        foreach (var command in await link.TakeCommandsAsync(Agv, _received, Token))
        {
            _received = command.Number;
            foreach (var report in Done(command))
            {
                await link.ReportAsync(Agv, report, Token);
            }
        }

        await _events.Inner.FlushAsync(Token);
    }

    private static IEnumerable<AgvReport> Done(AgvOutgoingCommand command) => command switch
    {
        AgvPositionResetCommand => [new AgvPositionResetCompletedReport(command.Number)],
        AgvLowerCarrierCommand => [new AgvCarrierLoweredReport(command.Number)],
        AgvMotionCommand motion =>
        [
            new AgvMotionReceivedReport(motion.Number),
            .. motion.Steps.Select<AgvStep, AgvReport>(step => step switch
            {
                AgvForwardStep forward => new AgvMovedReport(motion.Number, AgvMoveDirection.Forward, forward.To),
                AgvBackwardStep backward => new AgvMovedReport(motion.Number, AgvMoveDirection.Backward, backward.To),
                AgvRotateStep rotate => new AgvRotatedReport(motion.Number, rotate.Heading),
                _ => throw new InvalidOperationException($"このテストでは出ない動作です：{step}"),
            }),
        ],
        _ => throw new InvalidOperationException($"このテストでは出ないコマンドです：{command}"),
    };

    /// <summary>本物のイベントの届け先へ渡すが、決めた種類だけは公開に失敗する。</summary>
    private sealed class SwitchablePublisher : IEventPublisher
    {
        public InProcessEvents Inner { get; } = new();

        public Type? FailOn { get; set; }

        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent =>
            integrationEvent.GetType() == FailOn
                ? throw new InvalidOperationException("公開に失敗しました（テスト）。")
                : Inner.PublishAsync(integrationEvent, cancellationToken);
    }
}
