using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 中断した搬送のやり直しと取りやめ（docs/domain/dispatching.md「中断した搬送のやり直しと取りやめ」）のテスト。
/// </summary>
public class InterruptedTransportTests
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly TransferPoint Station = new(new PanelId("S"), "station-1");
    private static readonly TransferPoint Device = new(new PanelId("D"), "device-1");

    private static readonly TransportRequest Delivery = new(
        Requester: "ToolPlanning",
        CargoRefs: ["C-1"],
        Source: Station,
        Destination: Device,
        Carrier: new CarrierTypeId("X"),
        Priority: TransportPriority.Unranked,
        NeededBy: new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));

    private static Transport Assigned()
    {
        var transport = new Transport(new TransportId(1), Delivery);
        transport.Assign(Agv);
        return transport;
    }

    private static Transport InterruptedAfter(Action<Transport> advance)
    {
        var transport = Assigned();
        advance(transport);
        transport.Interrupt();
        return transport;
    }

    private static void ToSourceTransfer(Transport t)
    {
        t.OnArrived(Station.Panel);
        t.OnCarrierLowered();
    }

    private static void Loaded(Transport t)
    {
        ToSourceTransfer(t);
        t.OnTransferCompleted();
        t.OnCarrierRaised();
    }

    private static void ToDestinationTransfer(Transport t)
    {
        Loaded(t);
        t.OnArrived(Device.Panel);
        t.OnCarrierLowered();
    }

    // ---- やり直す ----

    [Fact]
    public void 積んでいなければ搬送元へ向かうところからやり直す()
    {
        var transport = InterruptedAfter(_ => { });

        var outcome = transport.Retry(carrierRaised: true);

        Assert.Equal(InterruptedTransportResult.Resumed, outcome.Result);
        Assert.Equal(TransportStage.MovingToSource, transport.Stage);
        Assert.Equal([new MoveAgv(Agv, Station.Panel)], outcome.Actions);
        Assert.Null(transport.InterruptedAt);
    }

    [Fact]
    public void 積んでいれば搬送先へ向かうところからやり直す()
    {
        var transport = InterruptedAfter(Loaded);

        var outcome = transport.Retry(carrierRaised: true);

        Assert.Equal(TransportStage.MovingToDestination, transport.Stage);
        Assert.Equal([new MoveAgv(Agv, Device.Panel)], outcome.Actions);
    }

    [Fact]
    public void キャリアが下がっていればまず上げてから向かう()
    {
        var transport = InterruptedAfter(_ => { }); // 搬送元へ向かう途中（キャリアは下がっていた）

        var outcome = transport.Retry(carrierRaised: false);

        Assert.Equal(TransportStage.RaisingForRetry, transport.Stage);
        Assert.Equal([new RaiseCarrier(Agv)], outcome.Actions);

        var raised = transport.OnCarrierRaised();
        Assert.Equal(TransportStage.MovingToSource, transport.Stage);
        Assert.Equal([new MoveAgv(Agv, Station.Panel)], raised.Actions);
    }

    // ---- 上げ下げの途中で異常になった（docs/domain/system.md「外部とのやり取りと、再起動の決まり」。2026-12-12 に決定） ----

    /// <summary>上げ下げの5つの段階のどれかまで進める（どれも、上げ下げのコマンドをもう出している）。</summary>
    private static void ToCarrierStage(Transport t, string stage)
    {
        switch (stage)
        {
            case "搬送元で下げる":
                t.OnArrived(Station.Panel);
                break;
            case "搬送元で上げる":
                ToSourceTransfer(t);
                t.OnTransferCompleted();
                break;
            case "搬送先で下げる":
                Loaded(t);
                t.OnArrived(Device.Panel);
                break;
            case "搬送先で降ろさずに上げる":
                Loaded(t);
                t.OnArrived(Device.Panel);
                t.RequestCancel(); // 下げている途中で取りやめを頼んだ：下がったら、降ろさずに上げる
                t.OnCarrierLowered();
                break;
            case "やり直しのために上げる":
                t.Interrupt();
                t.Retry(carrierRaised: false);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(stage), stage, "想定していない段階です。");
        }
    }

    [Theory]
    [InlineData("搬送元で下げる")]
    [InlineData("搬送元で上げる")]
    [InlineData("搬送先で下げる")]
    [InlineData("搬送先で降ろさずに上げる")]
    [InlineData("やり直しのために上げる")]
    public void 上げ下げの途中で異常になったら受け渡しの途中で中断したとしてやり直せず取りやめると所在不明にする(string stage)
    {
        var transport = InterruptedAfter(t => ToCarrierStage(t, stage));

        Assert.True(transport.InterruptedDuringTransfer);
        Assert.Equal(InterruptedTransportResult.CannotRetryDuringTransfer, transport.Retry(carrierRaised: false).Result);
        var canceled = Assert.IsType<NotifyCanceled>(Assert.Single(transport.CancelInterrupted().Actions));
        Assert.Equal((false, true), (canceled.Loaded, canceled.CargoLost));
    }

    [Fact]
    public void 上げ下げのコマンドを出さずにおいたところで異常になったらやり直せる()
    {
        var transport = InterruptedAfter(t =>
        {
            t.Pause(PauseReason.OperationStopped);
            t.OnArrived(Station.Panel); // 停止中なので、下げるコマンドは出さずにおく
        });

        Assert.False(transport.InterruptedDuringTransfer);
        Assert.Equal(InterruptedTransportResult.Resumed, transport.Retry(carrierRaised: true).Result);
    }

    [Fact]
    public void 受け渡しの途中で中断した搬送はやり直せない()
    {
        var transport = InterruptedAfter(ToSourceTransfer); // 許可を頼んで、完了の通知がまだ

        var outcome = transport.Retry(carrierRaised: false);

        Assert.Equal(InterruptedTransportResult.CannotRetryDuringTransfer, outcome.Result);
        Assert.Empty(outcome.Actions);
        Assert.Equal(TransportStage.Interrupted, transport.Stage);
    }

    [Fact]
    public void 中断した搬送にもう一度異常が届いても受け渡しの途中で中断した覚えを消さず知らせもしない()
    {
        var transport = InterruptedAfter(ToSourceTransfer); // 許可を頼んで、完了の通知がまだ

        var actions = transport.Interrupt();

        Assert.Empty(actions);
        Assert.Equal(TransportStage.Interrupted, transport.Stage);
        Assert.Equal(TransportStage.TransferringAtSource, transport.InterruptedAt);
        Assert.True(transport.InterruptedDuringTransfer);
        Assert.Equal(InterruptedTransportResult.CannotRetryDuringTransfer, transport.Retry(carrierRaised: false).Result);
    }

    [Fact]
    public void 搬送先で降ろし終えていればキャリアを上げて完了にする()
    {
        var transport = InterruptedAfter(t =>
        {
            ToDestinationTransfer(t);
            t.OnTransferCompleted();
        });

        var lowered = transport.Retry(carrierRaised: false);
        Assert.Equal([new RaiseCarrier(Agv)], lowered.Actions);
        Assert.Equal([new NotifyCompleted(transport.Id)], transport.OnCarrierRaised().Actions);
    }

    [Fact]
    public void 搬送先で降ろし終えていてキャリアが上がっていればすぐ完了にする()
    {
        var transport = InterruptedAfter(t =>
        {
            ToDestinationTransfer(t);
            t.OnTransferCompleted();
        });

        var outcome = transport.Retry(carrierRaised: true);

        Assert.Equal(InterruptedTransportResult.Completed, outcome.Result);
        Assert.Equal(TransportStage.Completed, transport.Stage);
        Assert.Equal([new NotifyCompleted(transport.Id)], outcome.Actions);
    }

    [Fact]
    public void 中断していない搬送はやり直せない()
    {
        var transport = Assigned();

        Assert.Equal(InterruptedTransportResult.NotInterrupted, transport.Retry(carrierRaised: true).Result);
    }

    // ---- 取りやめる ----

    [Fact]
    public void 積んでいなければそのまま取りやめる()
    {
        var transport = InterruptedAfter(_ => { });

        var outcome = transport.CancelInterrupted();

        Assert.Equal(InterruptedTransportResult.Canceled, outcome.Result);
        Assert.Equal(TransportStage.Canceled, transport.Stage);
        Assert.Equal([new NotifyCanceled(transport.Id, Agv, Loaded: false)], outcome.Actions);
    }

    [Fact]
    public void 積んでいれば積んだまま止まったとして取りやめる()
    {
        var transport = InterruptedAfter(Loaded);

        Assert.Equal([new NotifyCanceled(transport.Id, Agv, Loaded: true)], transport.CancelInterrupted().Actions);
    }

    [Fact]
    public void 受け渡しの途中で中断していたら消耗品の所在がわからなくなったとして取りやめる()
    {
        var transport = InterruptedAfter(ToSourceTransfer);

        Assert.Equal([new NotifyCanceled(transport.Id, Agv, Loaded: false, CargoLost: true)], transport.CancelInterrupted().Actions);
    }

    [Fact]
    public void 搬送先で降ろし終えていれば取りやめても完了にする()
    {
        var transport = InterruptedAfter(t =>
        {
            ToDestinationTransfer(t);
            t.OnTransferCompleted();
        });

        var outcome = transport.CancelInterrupted();

        Assert.Equal(InterruptedTransportResult.Completed, outcome.Result);
        Assert.Equal([new NotifyCompleted(transport.Id)], outcome.Actions);
    }

    // ---- 受け渡しの途中で中断したあとに届いた完了（docs/domain/system.md「外部とのやり取りと、再起動の決まり」。2026-12-10 に決定） ----

    [Fact]
    public void 積み込みの途中で中断したあとに完了が届いたら積んだと記録して搬送先へ向かうところからやり直せる()
    {
        var transport = InterruptedAfter(ToSourceTransfer);

        var completed = transport.OnTransferCompleted();

        Assert.True(completed.Accepted);
        Assert.Empty(completed.Actions); // 中断したままなので、何も頼まない
        Assert.Equal(TransportStage.Interrupted, transport.Stage);
        Assert.False(transport.InterruptedDuringTransfer);

        var retried = transport.Retry(carrierRaised: false);
        Assert.Equal(InterruptedTransportResult.Resumed, retried.Result);
        Assert.Equal([new RaiseCarrier(Agv)], retried.Actions);
        Assert.Equal([new MoveAgv(Agv, Device.Panel)], transport.OnCarrierRaised().Actions);
    }

    [Fact]
    public void 積み込みの途中で中断したあとに完了が届いたら取りやめても所在不明にせず積んだまま止まったとする()
    {
        var transport = InterruptedAfter(ToSourceTransfer);
        transport.OnTransferCompleted();

        Assert.Equal([new NotifyCanceled(transport.Id, Agv, Loaded: true, CargoLost: false)], transport.CancelInterrupted().Actions);
    }

    [Fact]
    public void 降ろしの途中で中断したあとに完了が届いたら降ろし終えたと記録して取りやめても完了にする()
    {
        var transport = InterruptedAfter(ToDestinationTransfer);

        Assert.True(transport.OnTransferCompleted().Accepted);
        var outcome = transport.CancelInterrupted();

        Assert.Equal(InterruptedTransportResult.Completed, outcome.Result);
        Assert.Equal([new NotifyCompleted(transport.Id)], outcome.Actions);
    }

    [Fact]
    public void 受け渡しの途中でないところで中断した搬送に届いた完了は段階と合わない()
    {
        var transport = InterruptedAfter(_ => { }); // 搬送元へ向かう途中

        Assert.False(transport.OnTransferCompleted().Accepted);
        Assert.Equal([new NotifyCanceled(transport.Id, Agv, Loaded: false)], transport.CancelInterrupted().Actions);
    }

    [Fact]
    public void 中断していない搬送はこの取りやめで取りやめられない()
    {
        var transport = Assigned();

        Assert.Equal(InterruptedTransportResult.NotInterrupted, transport.CancelInterrupted().Result);
        Assert.Equal(TransportStage.MovingToSource, transport.Stage);
    }
}
