using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// キャリアを下げる指示が残ったまま、止めたり切り離したりしたときのテスト（docs/domain/traffic.md「まだ AGV に渡していないコマンドの取り下げ」「コントロールステータス」）。
/// ランダムな現場のテストで見つけた誤りの、固定のテスト。
/// </summary>
/// <remarks>A →(0度) T。T は受け渡しパネルで、AG0001 は T にいる。</remarks>
public class StoppedCarrierTests
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly PanelId A = new("A");
    private static readonly CancellationToken None = CancellationToken.None;

    private static async Task<TrafficService> LoweringAsync()
    {
        var map = TrafficFactory.MapOf(
            [new Panel(A, PanelType.Normal, false), new Panel(new PanelId("T"), PanelType.Transfer, false)],
            [new Connection(A, new PanelId("T"), 800, new Heading(0), OneWay: false)]);
        var service = TrafficFactory.Create(map, new RecordingPublisher(), TrafficFactory.Clock());
        await service.ReadyAgvAsync(Agv, new Pose("T", 0));
        await service.LowerCarrierAsync(Agv, "lower", None);
        return service;
    }

    [Fact]
    public async Task 渡し直したキャリアを下げる指示のあとは待機中に戻り上げたら行き先へ走る()
    {
        using var service = await LoweringAsync();
        await service.EmergencyStopAsync(Agv, None); // 下げる指示を取りに来る前なので、取り下げる
        var stop = (await service.HandleCommandRequestAsync(Agv, 1, None)).Single();
        await service.MoveAgvAsync(Agv, A, MoveDeadline.None, "move", None);
        await service.ClearAlarmAsync(Agv, None);
        var clear = (await service.HandleCommandRequestAsync(Agv, stop.Number, None)).Single();
        await service.HandleAlarmClearedAsync(Agv, clear.Number, None);
        var lower = Assert.IsType<LowerCarrierCommand>((await service.HandleCommandRequestAsync(Agv, clear.Number, None)).Single());
        await service.HandleCarrierLoweredAsync(Agv, lower.Number, None);

        Assert.Equal((AgvState.Idle, false), (service.GetAgv(Agv).State, service.GetAgv(Agv).CarrierRaised));

        await service.RaiseCarrierAsync(Agv, "raise", None);
        var raise = Assert.IsType<RaiseCarrierCommand>((await service.HandleCommandRequestAsync(Agv, lower.Number, None)).Single());
        await service.HandleCarrierRaisedAsync(Agv, raise.Number, None);

        Assert.IsType<MotionCommand>((await service.HandleCommandRequestAsync(Agv, raise.Number, None)).Single());
    }

    [Fact]
    public async Task キャリアの完了の知らせが届かないまま切り離してもマップへ戻せる()
    {
        using var service = await LoweringAsync();
        var lower = (await service.HandleCommandRequestAsync(Agv, 1, None)).Single();
        await service.HandleCommandRequestAsync(Agv, lower.Number, None); // 受け取った
        await service.ChangeControlStatusAsync(Agv, ControlStatus.Locked, PositionReset.None, None);
        await service.ChangeControlStatusAsync(Agv, ControlStatus.Detached, PositionReset.None, None); // 運び出して電源を切ったので、完了の知らせは、もう届かない

        Assert.True(await service.ChangeControlStatusAsync(Agv, ControlStatus.Auto, PositionReset.To(A, new Heading(0)), None));

        Assert.False(service.GetAgv(Agv).CarrierRaised); // 途中だったので、下がっているとして扱う
        Assert.False(service.GetAgv(Agv).HasUnfinishedCommands);
    }
}
