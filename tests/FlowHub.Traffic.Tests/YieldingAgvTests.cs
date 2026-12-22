using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 行き先へ行けないまま、ほかの AGV を塞いでいる AGV を、待機パネルへ退かせるテスト（docs/domain/traffic.md「行けないまま塞いでいる AGV」）。
/// </summary>
/// <remarks>
/// N →(180度) M →(180度) S の通路。M の東（90度）に待機パネル P。S はロックした AG0003 が塞いでいる。M の AG0002 は S へ、N の AG0001 は M へ向かう。
/// </remarks>
public class YieldingAgvTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly AgvSerialNumber Agv3 = new("AG0003");
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<(TrafficService Service, RecordingPublisher Events)> SouthIsHeldAsync()
    {
        var events = new RecordingPublisher();
        var service = TrafficFactory.Create(TrafficFactory.CorridorWithStandby(), events, new FakeTimeProvider(Start));
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("M", 90));
        await service.ReadyAgvAsync(Agv3, new Pose("S", 180), control: ControlStatus.Locked);
        Assert.Equal(MoveResult.Waiting, await service.MoveAgvForTransportAsync(Agv2, new PanelId("S"), MoveDeadline.At(Start), "transport-2", None));
        events.Clear();
        return (service, events);
    }

    private static Task<MoveResult> MoveAgv1ToMiddleAsync(TrafficService service) =>
        service.MoveAgvForTransportAsync(Agv1, new PanelId("M"), MoveDeadline.At(Start.AddMinutes(5)), "transport-1", None);

    private static async Task<MotionCommand?> MotionOf(TrafficService service, AgvSerialNumber agv, long after = 1) =>
        (await service.HandleCommandRequestAsync(agv, after, None)).OfType<MotionCommand>().SingleOrDefault();

    [Fact]
    public async Task 行けないまま塞いでいるAGVは待機パネルへ退き行き先が空いたら向かう()
    {
        var (service, events) = await SouthIsHeldAsync();
        using var _ = service;
        Assert.Null(await MotionOf(service, Agv2)); // だれも塞いでいなければ、退かない

        Assert.Equal(MoveResult.Started, await MoveAgv1ToMiddleAsync(service));

        var aside = await MotionOf(service, Agv2);
        Assert.Equal<TravelCommand>([new ForwardCommand(800, new PanelId("P"))], aside!.Steps);
        await service.HandleMoveCompletedAsync(Agv2, aside.Number, MoveDirection.Forward, new PanelId("P"), None);
        Assert.DoesNotContain(events.Published, e => e is AgvArrived); // 行き先に着いたのではない
        Assert.Equal(AgvWaiting.Blocked, service.GetAgv(Agv2).Waiting);

        // AG0001 が M を通り、AG0003 がいなくなったら、もとの行き先へ向かう
        var through = await MotionOf(service, Agv1);
        await service.HandleMoveCompletedAsync(Agv1, through!.Number, MoveDirection.Forward, new PanelId("M"), None);
        Assert.Contains(events.Published, e => e is AgvArrived { Agv: var agv } && agv == Agv1);
        await service.MoveAgvForTransportAsync(Agv1, new PanelId("N"), MoveDeadline.At(Start.AddMinutes(5)), "transport-1", None);
        await service.ChangeControlStatusAsync(Agv3, ControlStatus.Detached, PositionReset.None, None);

        var onward = await MotionOf(service, Agv1, through.Number);
        Assert.Equal<TravelCommand>([new BackwardCommand(800, new PanelId("N"))], onward!.Steps);
        await service.HandleMoveCompletedAsync(Agv1, onward.Number, MoveDirection.Backward, new PanelId("N"), None);
        var south = await MotionOf(service, Agv2, aside.Number);
        Assert.Equal(new PanelId("M"), Assert.IsType<BackwardCommand>(south!.Steps[0]).To);
    }

    [Fact]
    public async Task 運転状態が停止のあいだは退かせない()
    {
        var (service, _) = await SouthIsHeldAsync();
        using var _1 = service;
        await service.SetEvacuationEnabledAsync(false, None);

        Assert.Equal(MoveResult.Waiting, await MoveAgv1ToMiddleAsync(service));

        Assert.Null(await MotionOf(service, Agv2));
    }
}
