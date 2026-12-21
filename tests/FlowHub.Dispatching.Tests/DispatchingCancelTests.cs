using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>配車の窓口のテスト：割り当てたあとの取りやめと、終わった搬送の覚え。</summary>
public class DispatchingCancelTests
{
    // ---- 割り当てたあとの取りやめ ----

    /// <summary>搬送元に着いてキャリアを下げ始めたところまで進める（受け渡しの許可はまだ）。</summary>
    private static async Task<TransportId> LoweringAtSource(DispatchingService service, FakeTraffic traffic)
    {
        var id = await service.RequestTransportAsync(Order(), None);
        traffic.SetAgv(S);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        return id;
    }

    private static TransportCanceled CanceledEvent(RecordingPublisher events) => Assert.Single(events.Of<TransportCanceled>());

    [Fact]
    public async Task 割り当て前の搬送も取りやめられ割り当て前に取りやめたことを要求元を添えて知らせる()
    {
        var (service, traffic, events) = await Setup(A);
        traffic.SetAgv(A, AgvState.EmergencyStopped); // 割り当てられる AGV がいない
        var id = await service.RequestTransportAsync(Order(), None);

        var result = await service.CancelAsync(id, TransportCancelScope.AnyStage, None);
        var again = await service.CancelAsync(id, TransportCancelScope.AnyStage, None);

        Assert.Equal(TransportCancelResult.Canceled, result);
        Assert.Empty(events.Of<TransportCanceled>()); // 止まった AGV はいないので、割り当てたあとの取りやめの知らせは出さない

        // 取りやめたのが頼んだ側でないとき（画面からの取りやめ）も、頼んだ側が頼んだ搬送の覚えと予約を片づけられるように知らせる
        var canceled = Assert.Single(events.Of<TransportCanceledBeforeAssignment>());
        Assert.Equal((id, Order().Requester, $"transport:{id}"), (canceled.Transport, canceled.Requester, canceled.Metadata.CorrelationId));
        Assert.Equal(TransportCancelResult.NotCancelable, again); // もう取りやめた搬送。知らせは重ねない
    }

    [Fact]
    public async Task 頼んだ側が割り当て前の搬送を取りやめても同じ知らせを出し割り当てたあとなら出さない()
    {
        var (service, traffic, events) = await Setup(A);
        traffic.SetAgv(A, AgvState.EmergencyStopped);
        var waiting = await service.RequestTransportAsync(Order(), None);

        Assert.Equal(TransportCancelResult.Canceled, await service.CancelAsync(waiting, TransportCancelScope.BeforeAssignment, None));
        Assert.Equal(waiting, Assert.Single(events.Of<TransportCanceledBeforeAssignment>()).Transport);

        traffic.SetAgv(A);
        var assigned = await service.RequestTransportAsync(Order(), None);
        Assert.Equal(TransportCancelResult.AlreadyAssigned, await service.CancelAsync(assigned, TransportCancelScope.BeforeAssignment, None));
        Assert.Single(events.Of<TransportCanceledBeforeAssignment>());
    }

    [Fact]
    public async Task 搬送元へ移動中に取りやめるとAGVを止めて何も積まずに取りやめたことを知らせる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);

        var result = await service.CancelAsync(id, TransportCancelScope.AnyStage, None);

        Assert.Equal(TransportCancelResult.Canceled, result);
        Assert.Equal([Agv], traffic.Stops);
        var canceled = CanceledEvent(events);
        Assert.Equal((id, "ToolPlanning", Agv, false), (canceled.Transport, canceled.Requester, canceled.Agv, canceled.Loaded));
    }

    [Fact]
    public async Task 何も積まずに取りやめたAGVにはほかの搬送を割り当てる()
    {
        var (service, traffic, _) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.CancelAsync(id, TransportCancelScope.AnyStage, None);

        var next = await service.RequestTransportAsync(Order(), None);

        Assert.Equal((Agv, S, $"transport:{next}"), traffic.Moves[^1]);
    }

    [Fact]
    public async Task 搬送元で許可の前に取りやめるとキャリアが下がったら上げて止まり何も積まずに取りやめる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await LoweringAtSource(service, traffic);

        var result = await service.CancelAsync(id, TransportCancelScope.AnyStage, None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        var beforeRaised = events.Of<TransportCanceled>().Count();
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(TransportCancelResult.Canceling, result);
        Assert.Empty(events.Of<TransferPermissionRequested>()); // 許可は出さない
        Assert.Equal([Agv], traffic.Raises);
        Assert.Equal(0, beforeRaised);
        Assert.False(CanceledEvent(events).Loaded);
    }

    [Fact]
    public async Task 搬送元で許可のあとに取りやめると受け渡しを終えてキャリアを上げたところで積んだまま取りやめる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await LoweringAtSource(service, traffic);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None); // 許可を頼んだ

        var result = await service.CancelAsync(id, TransportCancelScope.AnyStage, None);
        await service.ReportTransferCompletedAsync(id, None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(TransportCancelResult.Canceling, result);
        Assert.Equal([Agv], traffic.Raises);
        Assert.True(CanceledEvent(events).Loaded);
        Assert.DoesNotContain(traffic.Moves, m => m.To == D); // 搬送先へは向かわない
    }

    [Fact]
    public async Task 搬送先へ移動中に取りやめるとAGVを止めて積んだまま取りやめる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await LoadedTransport(service, traffic);

        var result = await service.CancelAsync(id, TransportCancelScope.AnyStage, None);

        Assert.Equal(TransportCancelResult.Canceled, result);
        Assert.Equal([Agv], traffic.Stops);
        Assert.True(CanceledEvent(events).Loaded);
    }

    [Fact]
    public async Task 積んだまま取りやめたAGVにはほかの搬送を割り当てない()
    {
        var (service, traffic, _) = await Setup(A);
        var id = await LoadedTransport(service, traffic);
        await service.CancelAsync(id, TransportCancelScope.AnyStage, None);
        var moves = traffic.Moves.Count;

        await service.RequestTransportAsync(Order(), None);

        Assert.Equal(moves, traffic.Moves.Count);
    }

    [Fact]
    public async Task 搬送先で許可の前に取りやめるとキャリアが下がったら上げて止まり積んだまま取りやめる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await LoadedTransport(service, traffic);
        traffic.SetAgv(D);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None);

        var result = await service.CancelAsync(id, TransportCancelScope.AnyStage, None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(TransportCancelResult.Canceling, result);
        Assert.Single(events.Of<TransferPermissionRequested>()); // 搬送元の許可だけ
        Assert.True(CanceledEvent(events).Loaded);
        Assert.Empty(events.Of<TransportCompleted>());
    }

    [Fact]
    public async Task 搬送先で許可のあとに取りやめると受け渡しを終えて完了として扱う()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await LoadedTransport(service, traffic);
        traffic.SetAgv(D);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None); // 搬送先の許可を頼んだ

        var result = await service.CancelAsync(id, TransportCancelScope.AnyStage, None);
        await service.ReportTransferCompletedAsync(id, None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(TransportCancelResult.Completing, result);
        Assert.Single(events.Of<TransportCompleted>());
        Assert.Empty(events.Of<TransportCanceled>());
    }

    [Fact]
    public async Task 中断した搬送と終えた搬送は取りやめられない()
    {
        var (service, traffic, _) = await Setup(A);
        var interrupted = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);

        var result = await service.CancelAsync(interrupted, TransportCancelScope.AnyStage, None);

        Assert.Equal(TransportCancelResult.NotCancelable, result);
        Assert.Empty(traffic.Stops);
    }

    [Fact]
    public async Task 割り当てたあとの取りやめでも知らない搬送は取りやめられない()
    {
        var (service, _, events) = await Setup(A);

        Assert.Equal(TransportCancelResult.UnknownTransport, await service.CancelAsync(new TransportId(99), TransportCancelScope.AnyStage, None));
        var unknown = Assert.Single(events.Of<UnknownTransportReported>()); // ログに残して捨てる（画面には出さない）
        Assert.Equal((new TransportId(99), UnknownTransportReport.Cancel), (unknown.Transport, unknown.Report));
    }

    [Fact]
    public async Task 停止中でも取りやめを受け付けキャリアを上げる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await LoweringAtSource(service, traffic);
        await service.StopAsync(None);

        var result = await service.CancelAsync(id, TransportCancelScope.AnyStage, None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(TransportCancelResult.Canceling, result);
        Assert.Equal([Agv], traffic.Raises);
        Assert.False(CanceledEvent(events).Loaded);
    }

    [Fact]
    public async Task 緊急停止中に取りやめたらアラームクリアのあとにキャリアを上げる()
    {
        var (service, traffic, _) = await Setup(A);
        var id = await LoweringAtSource(service, traffic);
        await service.OnAgvStoppedAsync(new AgvStopped(Meta(), Agv), None);

        await service.CancelAsync(id, TransportCancelScope.AnyStage, None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        var whileStopped = traffic.Raises.Count;
        await service.OnAgvResumedAsync(new AgvResumed(Meta(), Agv), None);

        Assert.Equal(0, whileStopped);
        Assert.Equal([Agv], traffic.Raises);
    }

    [Fact]
    public async Task 停止中に着いてキャリアを下げる前なら取りやめると下げずにすぐ取りやめる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.StopAsync(None);
        traffic.SetAgv(S);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None); // キャリアを下げるコマンドは出さずにおく

        var result = await service.CancelAsync(id, TransportCancelScope.AnyStage, None);

        Assert.Equal(TransportCancelResult.Canceled, result);
        Assert.Empty(traffic.Lowers);
        Assert.Empty(traffic.Raises);
        Assert.False(CanceledEvent(events).Loaded);
    }

    [Fact]
    public async Task 停止中にキャリアが下がって許可をまだ頼んでいなければ許可を出さずにキャリアを上げる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await LoweringAtSource(service, traffic);
        await service.StopAsync(None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None); // 許可は頼まずにおく

        var result = await service.CancelAsync(id, TransportCancelScope.AnyStage, None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(TransportCancelResult.Canceling, result);
        Assert.Empty(events.Of<TransferPermissionRequested>());
        Assert.Equal([Agv], traffic.Raises);
        Assert.False(CanceledEvent(events).Loaded);
    }

    [Fact]
    public async Task 停止中に受け渡しを終えてキャリアを上げる前なら取りやめるとすぐにキャリアを上げる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await LoweringAtSource(service, traffic);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.StopAsync(None);
        await service.ReportTransferCompletedAsync(id, None); // キャリアを上げるコマンドは出さずにおく
        var beforeCancel = traffic.Raises.Count;

        var result = await service.CancelAsync(id, TransportCancelScope.AnyStage, None);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);

        Assert.Equal(0, beforeCancel);
        Assert.Equal(TransportCancelResult.Canceling, result);
        Assert.Equal([Agv], traffic.Raises);
        Assert.True(CanceledEvent(events).Loaded);
    }

    // ---- 終わった搬送の覚え ----

    [Fact]
    public async Task 終わった搬送は決めた件数まで覚えそれより古いものは忘れる()
    {
        var (service, _, _) = await Setup(A, finishedTransportsKept: 1);
        await service.RequestTransportAsync(Order(), None); // AGV を割り当てる
        var second = await service.RequestTransportAsync(Order(), None); // 待つ
        var third = await service.RequestTransportAsync(Order(), None); // 待つ

        await service.CancelAsync(second, TransportCancelScope.AnyStage, None);
        Assert.Equal(TransportCancelResult.NotCancelable, await service.CancelAsync(second, TransportCancelScope.AnyStage, None)); // 終わったばかりの搬送は覚えている

        await service.CancelAsync(third, TransportCancelScope.AnyStage, None);

        Assert.Equal(TransportCancelResult.NotCancelable, await service.CancelAsync(third, TransportCancelScope.AnyStage, None));
        Assert.Equal(TransportCancelResult.UnknownTransport, await service.CancelAsync(second, TransportCancelScope.AnyStage, None)); // 古いほうは忘れた（知らない搬送と同じ）
    }

    [Fact]
    public async Task 忘れた搬送への遅れた取りやめと受け渡しの完了は知らない搬送として返しログのために知らせて捨てる()
    {
        var (service, traffic, events) = await Setup(A, finishedTransportsKept: 1);
        var first = await LoadedTransport(service, traffic);
        await CompleteTransport(service, traffic, first);
        var second = await service.RequestTransportAsync(Order(), None);
        await service.CancelAsync(second, TransportCancelScope.AnyStage, None); // first を忘れた

        var cancel = await service.CancelAsync(first, TransportCancelScope.AnyStage, None);
        var completed = await service.ReportTransferCompletedAsync(first, None);

        Assert.Equal((TransportCancelResult.UnknownTransport, TransferCompletionResult.UnknownTransport), (cancel, completed));
        Assert.Equal(
            [(first, UnknownTransportReport.Cancel), (first, UnknownTransportReport.TransferCompleted)],
            events.Of<UnknownTransportReported>().Select(e => (e.Transport, e.Report)));
        Assert.Empty(events.Of<TransportReportMismatched>());
    }

    [Fact]
    public async Task 受け渡しの完了は段階と合えば受け付け合わなければ段階と合わないと返す()
    {
        var (service, traffic, _) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None); // 搬送元へ移動している途中

        Assert.Equal(TransferCompletionResult.Mismatched, await service.ReportTransferCompletedAsync(id, None));

        traffic.SetAgv(S);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        Assert.Equal(TransferCompletionResult.Accepted, await service.ReportTransferCompletedAsync(id, None));
    }
}
