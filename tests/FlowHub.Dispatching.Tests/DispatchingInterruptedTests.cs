using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>配車の窓口のテスト：中断した搬送のやり直しと取りやめ。</summary>
public class DispatchingInterruptedTests
{
    // ---- 中断した搬送のやり直しと取りやめ ----

    [Fact]
    public async Task 中断した搬送はAGVが動かせるようになるまでやり直せない()
    {
        var (service, traffic, _) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(A, AgvState.Error);

        Assert.Equal(InterruptedTransportResult.AgvNotReady, await service.RetryInterruptedAsync(id, None));
        Assert.Equal(InterruptedTransportResult.AgvNotReady, await service.CancelInterruptedAsync(id, None));
    }

    [Fact]
    public async Task 位置リセットのあとにやり直すと搬送元へ向かう()
    {
        var (service, traffic, _) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(A); // 位置リセットが済んで待機中
        traffic.Moves.Clear();

        var result = await service.RetryInterruptedAsync(id, None);

        Assert.Equal(InterruptedTransportResult.Resumed, result);
        Assert.Equal((Agv, S), (traffic.Moves.Single().Agv, traffic.Moves.Single().To));
    }

    [Fact]
    public async Task 緊急停止のあと異常で中断して位置リセットしたらやり直すと搬送元へ向かう()
    {
        var (service, traffic, _) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvStoppedAsync(new AgvStopped(Meta(), Agv), None);
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(A); // 位置リセットが済んで待機中（交通整理は緊急停止も解いている）
        await service.OnAgvPositionResetCompletedAsync(new AgvPositionResetCompleted(Meta(), Agv), None);
        traffic.Moves.Clear();

        var result = await service.RetryInterruptedAsync(id, None);

        Assert.Equal(InterruptedTransportResult.Resumed, result);
        Assert.Equal((Agv, S), (traffic.Moves.Single().Agv, traffic.Moves.Single().To));
    }

    [Fact]
    public async Task 緊急停止のあと異常で中断してやり直してから位置リセットの完了が届いても搬送元へ向かう()
    {
        var (service, traffic, _) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvStoppedAsync(new AgvStopped(Meta(), Agv), None);
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(A); // 位置リセットが済んで待機中。配車への知らせは、まだ届いていない
        traffic.Moves.Clear();
        await service.RetryInterruptedAsync(id, None);

        await service.OnAgvPositionResetCompletedAsync(new AgvPositionResetCompleted(Meta(), Agv), None);

        Assert.Equal((Agv, S), (traffic.Moves.Single().Agv, traffic.Moves.Single().To));
    }

    [Fact]
    public async Task 中断した搬送を取りやめると知らせてAGVを空ける()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(A);

        var result = await service.CancelInterruptedAsync(id, None);

        Assert.Equal(InterruptedTransportResult.Canceled, result);
        var canceled = Assert.Single(events.Of<TransportCanceled>());
        Assert.Equal((id, false, false), (canceled.Transport, canceled.Loaded, canceled.CargoLost));
        Assert.Empty(service.ListAssignments());
    }

    [Fact]
    public async Task 受け渡しの途中で中断した搬送を取りやめると消耗品の所在がわからなくなったと知らせる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None); // 許可を頼んだ
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(S, AgvState.Idle, carrierRaised: false);

        Assert.Equal(AssignedTransportStage.InterruptedDuringTransfer, Assert.Single(service.ListAssignments()).Stage);
        Assert.Equal(InterruptedTransportResult.CannotRetryDuringTransfer, await service.RetryInterruptedAsync(id, None));
        await service.CancelInterruptedAsync(id, None);

        Assert.True(Assert.Single(events.Of<TransportCanceled>()).CargoLost);
    }

    [Fact]
    public async Task 受け渡しの途中で中断した搬送にもう一度異常が届いてもやり直せず中断を2回知らせない()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None); // 許可を頼んだ
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);

        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(S, AgvState.Idle, carrierRaised: false);

        Assert.Single(events.Of<TransportInterrupted>());
        Assert.Equal(InterruptedTransportResult.CannotRetryDuringTransfer, await service.RetryInterruptedAsync(id, None));
        await service.CancelInterruptedAsync(id, None);
        Assert.True(Assert.Single(events.Of<TransportCanceled>()).CargoLost);
    }

    [Fact]
    public async Task 受け渡しの途中で中断した搬送にあとから完了が届いたら受け渡しは済んだとして食い違いにせずやり直せる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None); // 許可を頼んだ
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(S, AgvState.Idle, carrierRaised: false);

        await service.ReportTransferCompletedAsync(id, None);

        Assert.Empty(events.Of<TransportReportMismatched>());
        Assert.Equal(AssignedTransportStage.Interrupted, Assert.Single(service.ListAssignments()).Stage);
        Assert.Equal(InterruptedTransportResult.Resumed, await service.RetryInterruptedAsync(id, None));
        Assert.Equal([Agv], traffic.Raises); // キャリアを上げてから、搬送先へ向かう
    }

    [Fact]
    public async Task 受け渡しの途中で中断した搬送にあとから完了が届いたら取りやめても所在不明にしない()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None); // 許可を頼んだ
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(S, AgvState.Idle, carrierRaised: false);
        await service.ReportTransferCompletedAsync(id, None);

        await service.CancelInterruptedAsync(id, None);

        var canceled = Assert.Single(events.Of<TransportCanceled>());
        Assert.Equal((true, false), (canceled.Loaded, canceled.CargoLost)); // 積んだまま止まった
        Assert.True(service.IsLoaded(Agv));
    }

    // ---- 上げ下げの途中で緊急停止して位置リセットした（交通整理は上げ下げを捨てる） ----

    [Fact]
    public async Task キャリアを下げる途中で緊急停止して位置リセットしたら受け渡しの途中で中断したと知らせる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None); // キャリアを下げる
        await service.OnAgvStoppedAsync(new AgvStopped(Meta(), Agv), None);
        traffic.SetAgv(S, AgvState.Idle, carrierRaised: false); // 位置リセットが済んで待機中（上げ下げは捨てた）

        await service.OnAgvPositionResetCompletedAsync(new AgvPositionResetCompleted(Meta(), Agv), None);

        Assert.Equal(id, Assert.Single(events.Of<TransportInterrupted>()).Transport);
        Assert.Equal(AssignedTransportStage.InterruptedDuringTransfer, Assert.Single(service.ListAssignments()).Stage);
        Assert.Equal(InterruptedTransportResult.CannotRetryDuringTransfer, await service.RetryInterruptedAsync(id, None));
        await service.CancelInterruptedAsync(id, None);
        var canceled = Assert.Single(events.Of<TransportCanceled>());
        Assert.Equal((false, true), (canceled.Loaded, canceled.CargoLost)); // 人が現物を確かめる
    }

    [Fact]
    public async Task 積み込んだあとキャリアを上げる途中で緊急停止して位置リセットしたら受け渡しの途中で中断したと知らせる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.ReportTransferCompletedAsync(id, None); // キャリアを上げる
        await service.OnAgvStoppedAsync(new AgvStopped(Meta(), Agv), None);
        traffic.SetAgv(S, AgvState.Idle, carrierRaised: false);

        await service.OnAgvPositionResetCompletedAsync(new AgvPositionResetCompleted(Meta(), Agv), None);

        Assert.Single(events.Of<TransportInterrupted>());
        Assert.Equal(AssignedTransportStage.InterruptedDuringTransfer, Assert.Single(service.ListAssignments()).Stage);
        await service.CancelInterruptedAsync(id, None);
        Assert.True(Assert.Single(events.Of<TransportCanceled>()).CargoLost);
    }

    [Fact]
    public async Task 上げ下げの途中で位置リセットして中断した搬送に遅れた完了が届いたら食い違いとして中断したままにする()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.ReportTransferCompletedAsync(id, None); // キャリアを上げる
        await service.OnAgvStoppedAsync(new AgvStopped(Meta(), Agv), None);
        traffic.SetAgv(S, AgvState.Idle, carrierRaised: false);
        await service.OnAgvPositionResetCompletedAsync(new AgvPositionResetCompleted(Meta(), Agv), None);

        var result = await service.ReportTransferCompletedAsync(id, None); // 同じ完了が重なって届いた

        Assert.Equal(TransferCompletionResult.Mismatched, result);
        Assert.Equal(AssignedTransportStage.InterruptedDuringTransfer, Assert.Single(service.ListAssignments()).Stage);
    }

    // ---- 緊急停止せずに位置リセットした・上げ下げの途中で異常になった（docs/domain/system.md「外部とのやり取りと、再起動の決まり」。2026-12-12 に決定） ----

    [Fact]
    public async Task キャリアを下げる途中で緊急停止せずに位置リセットしたら受け渡しの途中で中断したと知らせる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None); // キャリアを下げる（AGV に渡す前に位置リセットした）
        traffic.SetAgv(S); // 位置リセットが済んで待機中（上げ下げは捨てた）

        await service.OnAgvPositionResetCompletedAsync(new AgvPositionResetCompleted(Meta(), Agv), None);

        Assert.Equal(id, Assert.Single(events.Of<TransportInterrupted>()).Transport);
        Assert.Equal(AssignedTransportStage.InterruptedDuringTransfer, Assert.Single(service.ListAssignments()).Stage);
        Assert.Equal(InterruptedTransportResult.CannotRetryDuringTransfer, await service.RetryInterruptedAsync(id, None));
        await service.CancelInterruptedAsync(id, None);
        var canceled = Assert.Single(events.Of<TransportCanceled>());
        Assert.Equal((false, true), (canceled.Loaded, canceled.CargoLost)); // 人が現物を確かめる
    }

    [Fact]
    public async Task 搬送元へ向かう途中で緊急停止せずに位置リセットしても搬送は中断しない()
    {
        var (service, traffic, events) = await Setup(A);
        await service.RequestTransportAsync(Order(), None);
        traffic.SetAgv(A);

        await service.OnAgvPositionResetCompletedAsync(new AgvPositionResetCompleted(Meta(), Agv), None);

        Assert.Empty(events.Of<TransportInterrupted>());
        Assert.Equal(AssignedTransportStage.MovingToSource, Assert.Single(service.ListAssignments()).Stage);
    }

    [Fact]
    public async Task キャリアを下げる途中で異常になったら受け渡しの途中で中断したと知らせてやり直せない()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None); // キャリアを下げる
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);
        traffic.SetAgv(S, AgvState.Idle, carrierRaised: false); // 位置リセットが済んで待機中
        await service.OnAgvPositionResetCompletedAsync(new AgvPositionResetCompleted(Meta(), Agv), None);

        Assert.Equal(id, Assert.Single(events.Of<TransportInterrupted>()).Transport); // 位置リセットで2回は知らせない
        Assert.Equal(AssignedTransportStage.InterruptedDuringTransfer, Assert.Single(service.ListAssignments()).Stage);
        Assert.Equal(InterruptedTransportResult.CannotRetryDuringTransfer, await service.RetryInterruptedAsync(id, None));
        await service.CancelInterruptedAsync(id, None);
        Assert.True(Assert.Single(events.Of<TransportCanceled>()).CargoLost);
    }

    [Fact]
    public async Task キャリアを下げるコマンドを出す前に緊急停止していたら位置リセットのあとに下げる()
    {
        var (service, traffic, events) = await Setup(A);
        await service.RequestTransportAsync(Order(), None);
        await service.OnAgvStoppedAsync(new AgvStopped(Meta(), Agv), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None); // 緊急停止中なので、下げるコマンドは出さずにおく
        traffic.SetAgv(S);
        Assert.Empty(traffic.Lowers);

        await service.OnAgvPositionResetCompletedAsync(new AgvPositionResetCompleted(Meta(), Agv), None);

        Assert.Equal([Agv], traffic.Lowers);
        Assert.Empty(events.Of<TransportInterrupted>());
    }
}
