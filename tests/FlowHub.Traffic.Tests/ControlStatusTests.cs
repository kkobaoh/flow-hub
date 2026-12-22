using FlowHub.BuildingBlocks;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Domain;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// コントロールステータス（オート、割り当て停止、マニュアル、ロック、切り離し）のテスト。
/// </summary>
public class ControlStatusTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly DateTimeOffset Now = new(2026, 11, 19, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>AG0001 は N（180度）、AG0002 は十字路の真ん中 M（270度）で待機中。</summary>
    private static async Task<TrafficService> TwoAgvsAsync()
    {
        var service = TrafficFactory.Create(TrafficFactory.Crossroads(), new IgnoringPublisher(), new FakeTimeProvider(Now));
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("M", 270));
        return service;
    }

    private static Task<bool> ChangeAsync(TrafficService service, AgvSerialNumber agv, ControlStatus status, Pose? position = null) =>
        service.ChangeControlStatusAsync(agv, status, position is null ? PositionReset.None : PositionReset.To(new PanelId(position.NodeId), new Heading(position.Heading)), None);

    // ---- 切り替えの条件 ----

    [Fact]
    public async Task ステータスはAGVの様子に載る()
    {
        var service = await TwoAgvsAsync();

        await ChangeAsync(service, Agv2, ControlStatus.AssignmentPaused);

        Assert.Equal(ControlStatus.Auto, service.GetAgv(Agv1).Control);
        Assert.Equal(ControlStatus.AssignmentPaused, service.GetAgv(Agv2).Control);
    }

    [Fact]
    public async Task 割り当て停止とオートには走っている間でも切り替えられる()
    {
        var service = await TwoAgvsAsync();
        await service.MoveAgvAsync(Agv1, new PanelId("M"), MoveDeadline.None, "move", None); // M は AG0002 がいるが、まずは走らせる

        await service.MoveAgvAsync(Agv2, new PanelId("W"), MoveDeadline.None, "move", None);
        await ChangeAsync(service, Agv2, ControlStatus.AssignmentPaused);
        await ChangeAsync(service, Agv2, ControlStatus.Auto);

        Assert.Equal(ControlStatus.Auto, service.GetAgv(Agv2).Control);
    }

    [Fact]
    public async Task マニュアルとロックには走っているときは切り替えられない()
    {
        var service = await TwoAgvsAsync();
        await service.MoveAgvAsync(Agv2, new PanelId("W"), MoveDeadline.None, "move", None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(service, Agv2, ControlStatus.Manual));
        await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(service, Agv2, ControlStatus.Locked));
    }

    [Fact]
    public async Task マニュアルとロックには待機中か緊急停止中なら切り替えられる()
    {
        var service = await TwoAgvsAsync();
        await service.EmergencyStopAsync(Agv1, None);

        await ChangeAsync(service, Agv1, ControlStatus.Manual);
        await ChangeAsync(service, Agv2, ControlStatus.Locked);

        Assert.Equal(ControlStatus.Manual, service.GetAgv(Agv1).Control);
        Assert.Equal(ControlStatus.Locked, service.GetAgv(Agv2).Control);
    }

    [Fact]
    public async Task 緊急停止中に行き先があってもマニュアルとロックに切り替えられ行き先と残りの経路を捨てる()
    {
        var service = await TwoAgvsAsync();
        await service.EmergencyStopAsync(Agv1, None); // 番号 2
        await service.MoveAgvAsync(Agv1, new PanelId("W"), MoveDeadline.None, "move", None);

        await ChangeAsync(service, Agv1, ControlStatus.Locked);
        await ChangeAsync(service, Agv1, ControlStatus.Auto);
        await service.ClearAlarmAsync(Agv1, None); // 番号 3
        await service.HandleCommandRequestAsync(Agv1, 2, None);
        await service.HandleAlarmClearedAsync(Agv1, 3, None);

        Assert.Equal(ControlStatus.Auto, service.GetAgv(Agv1).Control);
        Assert.Empty((await service.HandleCommandRequestAsync(Agv1, 3, None)).OfType<MotionCommand>()); // 捨てた行き先へは走り出さない
    }

    [Fact]
    public async Task 異常のときはマニュアルとロックに切り替えられない()
    {
        var service = await TwoAgvsAsync();
        await service.HandleAgvErrorAsync(Agv2, AgvReportedError.CrossMissed, None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(service, Agv2, ControlStatus.Locked));
    }

    [Fact]
    public async Task 切り離しにはロック中のときだけ切り替えられ予約を外す()
    {
        var service = await TwoAgvsAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => ChangeAsync(service, Agv2, ControlStatus.Detached));
        await ChangeAsync(service, Agv2, ControlStatus.Locked);
        await ChangeAsync(service, Agv2, ControlStatus.Detached);

        Assert.Equal(ControlStatus.Detached, service.GetAgv(Agv2).Control);
        Assert.False(service.IsReservedByOther(new PanelId("M"), Agv1));
    }

    [Fact]
    public async Task 切り離しから切り替えるには位置を指定し位置リセットが済んだら切り替わる()
    {
        var service = await TwoAgvsAsync();
        await ChangeAsync(service, Agv2, ControlStatus.Locked);
        await ChangeAsync(service, Agv2, ControlStatus.Detached);

        await Assert.ThrowsAsync<ArgumentException>(() => ChangeAsync(service, Agv2, ControlStatus.Auto));
        await ChangeAsync(service, Agv2, ControlStatus.Auto, new Pose("W", 270));
        var beforeCompleted = service.GetAgv(Agv2).Control;
        var commands = await service.HandleCommandRequestAsync(Agv2, 1, None);
        await service.HandlePositionResetCompletedAsync(Agv2, commands.Single().Number, None);

        Assert.Equal(ControlStatus.Detached, beforeCompleted);
        Assert.IsType<PositionResetCommand>(commands.Single());
        Assert.Equal(ControlStatus.Auto, service.GetAgv(Agv2).Control);
        Assert.Equal(AgvPosition.At(new PanelId("W"), new Heading(270)), service.GetAgv(Agv2).Position);
    }

    [Fact]
    public async Task 切り離しから戻す位置のパネルをほかのAGVが予約していたら受け付けず切り離しのまま()
    {
        var service = await TwoAgvsAsync();
        await ChangeAsync(service, Agv2, ControlStatus.Locked);
        await ChangeAsync(service, Agv2, ControlStatus.Detached);

        var accepted = await ChangeAsync(service, Agv2, ControlStatus.Auto, new Pose("N", 180)); // N には AG0001 がいる
        var commands = await service.HandleCommandRequestAsync(Agv2, 1, None);

        Assert.False(accepted);
        Assert.Equal(ControlStatus.Detached, service.GetAgv(Agv2).Control);
        Assert.Empty(commands);
    }

    [Fact]
    public async Task 切り離しから戻す位置のパネルがマップになければ受け付けず切り離しのまま()
    {
        var service = await TwoAgvsAsync();
        await ChangeAsync(service, Agv2, ControlStatus.Locked);
        await ChangeAsync(service, Agv2, ControlStatus.Detached);

        await Assert.ThrowsAsync<ArgumentException>(() => ChangeAsync(service, Agv2, ControlStatus.Auto, new Pose("NOWHERE", 0)));

        Assert.Equal(ControlStatus.Detached, service.GetAgv(Agv2).Control);
        Assert.Empty(await service.HandleCommandRequestAsync(Agv2, 1, None));
    }

    // ---- 受け付けるコマンド ----

    [Fact]
    public async Task ロック中は緊急停止と位置リセットを受け付けアラームクリアとキャリアを上げるは受け付けない()
    {
        var service = await TwoAgvsAsync();
        await ChangeAsync(service, Agv2, ControlStatus.Locked);

        await service.EmergencyStopAsync(Agv2, None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ClearAlarmAsync(Agv2, None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RaiseCarrierAsync(Agv2, "raise", None));
        Assert.True(await service.ResetPositionAsync(Agv2, new KnownAgvPosition(new PanelId("W"), new Heading(270)), None));
    }

    [Fact]
    public async Task 切り離し中はどのコマンドも受け付けない()
    {
        var service = await TwoAgvsAsync();
        await ChangeAsync(service, Agv2, ControlStatus.Locked);
        await ChangeAsync(service, Agv2, ControlStatus.Detached);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.EmergencyStopAsync(Agv2, None));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ResetPositionAsync(Agv2, new KnownAgvPosition(new PanelId("W"), new Heading(270)), None));
        Assert.Equal(MoveResult.NotSystemControlled, await service.MoveAgvAsync(Agv2, new PanelId("W"), MoveDeadline.None, "move", None)); // 動かす頼みは、結果の型で断る（2026-12-21）
    }

    [Theory]
    [InlineData(ControlStatus.Manual)]
    [InlineData(ControlStatus.Locked)]
    public async Task マニュアルとロックのAGVはシステムの判断では動かせない(ControlStatus status)
    {
        var service = await TwoAgvsAsync();
        await ChangeAsync(service, Agv2, status);

        var moved = await service.MoveAgvAsync(Agv2, new PanelId("W"), MoveDeadline.None, "move", None);
        var forTransport = await service.MoveAgvForTransportAsync(Agv2, new PanelId("W"), MoveDeadline.None, "transport", None);

        Assert.Equal((MoveResult.NotSystemControlled, MoveResult.NotSystemControlled), (moved, forTransport)); // 動かす頼みは、結果の型で断る（例外にしない。2026-12-21）
        Assert.Equal(AgvPosition.At(new PanelId("M"), new Heading(270)), service.GetAgv(Agv2).Position);
        Assert.Empty(await service.HandleCommandRequestAsync(Agv2, 1, None)); // 指示を出していない
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.LowerCarrierAsync(Agv2, "lower", None));
    }

    // ---- 全台の計画での扱い ----

    [Theory]
    [InlineData(ControlStatus.Manual)]
    [InlineData(ControlStatus.Locked)]
    public async Task マニュアルとロックのAGVは今いるパネルを塞ぐ障害物にする(ControlStatus status)
    {
        var service = await TwoAgvsAsync();
        await ChangeAsync(service, Agv2, status);

        var result = await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.None, "move", None);

        Assert.Equal(MoveResult.Waiting, result);
    }

    [Fact]
    public async Task 切り離したAGVは計画に入れずそのパネルは通れるようになる()
    {
        var service = await TwoAgvsAsync();
        await ChangeAsync(service, Agv2, ControlStatus.Locked);
        var whileLocked = await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.None, "move", None);

        await ChangeAsync(service, Agv2, ControlStatus.Detached);
        var motion = (await service.HandleCommandRequestAsync(Agv1, 1, None)).OfType<MotionCommand>().SingleOrDefault();

        Assert.Equal(MoveResult.Waiting, whileLocked);
        Assert.NotNull(motion); // 切り離したら計画を立て直し、塞がれていた AG0001 が出発する
    }
}
