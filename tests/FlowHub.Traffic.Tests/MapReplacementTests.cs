using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 止まっている AGV がいるときに、マップを差し替えるテスト（docs/domain/traffic.md「パネルとマップ」）。ランダムな現場のテストで見つけた誤りの、固定のテスト。
/// </summary>
/// <remarks>N →(180度) M →(180度) S の一本道。差し替えると、N と M の間が 800mm から 1200mm になる。</remarks>
public class MapReplacementTests
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan LongStop = TimeSpan.FromMinutes(1);

    private static readonly string[] PanelIds = ["N", "M", "S"];

    private static MapSnapshot Line(int first) => MapSnapshot.Create(
        PanelIds.Select(id => new Panel(new PanelId(id), PanelType.Normal, false)),
        [
            new Connection(new PanelId("N"), new PanelId("M"), first, new Heading(180), OneWay: false),
            new Connection(new PanelId("M"), new PanelId("S"), 800, new Heading(180), OneWay: false),
        ]).Snapshot!;

    private static async Task<(TrafficService Service, IMapEditor Map, FakeTimeProvider Clock)> HeadingSouthAsync()
    {
        var map = TrafficFactory.MapOf(Line(800).Panels, Line(800).Connections);
        var clock = TrafficFactory.Clock();
        var service = TrafficFactory.Create(map, new RecordingPublisher(), clock, planning: new TrafficPlanningOptions { EmergencyStopReplanDelay = LongStop });
        await service.ReadyAgvAsync(Agv, new Pose("N", 180));
        Assert.Equal(MoveResult.Started, await service.MoveAgvAsync(Agv, new PanelId("S"), MoveDeadline.None, "move", None));
        return (service, map, clock);
    }

    [Fact]
    public async Task 渡す前に止まって長く止まっているAGVはアラームクリアのあとに新しい版の経路で走る()
    {
        var (service, map, clock) = await HeadingSouthAsync();
        using var _ = service;
        await service.EmergencyStopAsync(Agv, None); // 動作コマンドを取りに来る前なので、取り下げる
        Assert.False(service.GetAgv(Agv).HasUnfinishedCommands);
        var stop = (await service.HandleCommandRequestAsync(Agv, 1, None)).Single();

        clock.Advance(LongStop); // 障害物とみなすので、計画し直さなくなる
        await service.WhenTimersIdleAsync();

        map.Publish(Line(1200));
        await service.MapPublishedAsync(None);
        await service.ClearAlarmAsync(Agv, None);
        var clear = (await service.HandleCommandRequestAsync(Agv, stop.Number, None)).OfType<AlarmClearCommand>().Single();
        await service.HandleAlarmClearedAsync(Agv, clear.Number, None);

        var motion = (await service.HandleCommandRequestAsync(Agv, clear.Number, None)).OfType<MotionCommand>().Single();
        Assert.Equal(new ForwardCommand(1200, new PanelId("M")), motion.Steps[0]);
    }

    [Fact]
    public async Task 走っている途中で止まったAGVは指示が残っていて使うことになっているパネルに行き先と予約を出す()
    {
        var (service, _, _) = await HeadingSouthAsync();
        using var _1 = service;
        var motion = (await service.HandleCommandRequestAsync(Agv, 1, None)).Single();
        await service.HandleCommandRequestAsync(Agv, motion.Number, None); // 受け取った
        await service.EmergencyStopAsync(Agv, None);

        var stopped = service.GetAgv(Agv);

        Assert.Equal(AgvState.EmergencyStopped, stopped.State);
        Assert.True(stopped.HasUnfinishedCommands);
        Assert.Equal(["M", "N", "S"], stopped.PanelsInUse.Select(p => p.Value).Order(StringComparer.Ordinal));
    }
}
