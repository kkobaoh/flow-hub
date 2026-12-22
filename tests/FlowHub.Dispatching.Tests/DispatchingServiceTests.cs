using Microsoft.Extensions.Time.Testing;
using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>配車の窓口のテスト：搬送の流れと、一時停止・中断・警告。</summary>
public class DispatchingServiceTests
{
    // ---- 搬送の流れ ----

    [Fact]
    public async Task 頼まれた搬送を待機中のAGVに割り当てて搬送元へ動かす()
    {
        var (service, traffic, _) = await Setup(A);

        var id = await service.RequestTransportAsync(Order(), None);

        Assert.Equal([(Agv, S, $"transport:{id}")], traffic.Moves);
    }

    [Fact]
    public async Task 搬送でAGVを動かすときは搬送の必要時刻を交通整理に渡す()
    {
        var (service, traffic, _) = await Setup(A);

        await service.RequestTransportAsync(Order(neededInMinutes: 15), None);

        Assert.Equal([Now.AddMinutes(15)], traffic.NeededBys);
    }

    [Fact]
    public async Task 搬送元に着いたらキャリアを下げ下がったら搬送の許可を頼む()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);

        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        Assert.Equal([Agv], traffic.Lowers);

        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        var permission = Assert.Single(events.Of<TransferPermissionRequested>());
        Assert.Equal((id, "station-1", TransferSide.Load), (permission.Transport, permission.Endpoint, permission.Side));
        Assert.Equal("ToolPlanning", permission.Requester); // 要求元を入れる
        Assert.Equal(["C-1"], permission.CargoRefs);
    }

    [Fact]
    public async Task 受け渡しが終わったらキャリアを上げ上がったら搬送先へ動かす()
    {
        var (service, traffic, _) = await Setup(A);

        var id = await LoadedTransport(service, traffic);

        Assert.Equal([Agv], traffic.Raises);
        Assert.Equal((Agv, D, $"transport:{id}"), traffic.Moves[^1]);
    }

    [Fact]
    public async Task 搬送先で降ろしたら完了を知らせ次の搬送を割り当てる()
    {
        var (service, traffic, events) = await Setup(A);
        var first = await LoadedTransport(service, traffic);
        var second = await service.RequestTransportAsync(Order(20), None); // AGV は使用中なので待つ

        await CompleteTransport(service, traffic, first);

        Assert.Equal("ToolPlanning", Assert.Single(events.Of<TransportCompleted>()).Requester);
        Assert.Equal(first, Assert.Single(events.Of<TransportCompleted>()).Transport);
        Assert.Equal((Agv, S, $"transport:{second}"), traffic.Moves[^1]);
    }

    [Fact]
    public async Task 割り当てられるAGVがいなければ待ちAGVが空いたら割り当てる()
    {
        var (service, traffic, _) = await Setup(A);
        traffic.SetAgv(A, AgvState.EmergencyStopped);
        await service.RequestTransportAsync(Order(), None);
        Assert.Empty(traffic.Moves);

        traffic.SetAgv(A);
        await service.OnAgvResumedAsync(new AgvResumed(Meta(), Agv), None);

        Assert.Single(traffic.Moves);
    }

    [Fact]
    public async Task AGVを割り当てたら要求元とAGVを添えて知らせ割り当てを待っているあいだは知らせない()
    {
        var (service, traffic, events) = await Setup(A);
        traffic.SetAgv(A, AgvState.EmergencyStopped);
        var id = await service.RequestTransportAsync(Order(), None);
        Assert.Empty(events.Of<TransportAssigned>()); // 割り当てられる AGV がいないので、待っている

        traffic.SetAgv(A);
        await service.OnAgvResumedAsync(new AgvResumed(Meta(), Agv), None);

        var assigned = Assert.Single(events.Of<TransportAssigned>());
        Assert.Equal((id, "ToolPlanning", Agv, $"transport:{id}"), (assigned.Transport, assigned.Requester, assigned.Agv, assigned.Metadata.CorrelationId));
    }

    [Fact]
    public async Task 割り当ての知らせに頼まれた時刻を添える()
    {
        var time = new FakeTimeProvider(Now);
        var (service, traffic, events) = await Setup(A, time);
        traffic.SetAgv(A, AgvState.EmergencyStopped);
        await service.RequestTransportAsync(Order(), None);

        time.Advance(TimeSpan.FromSeconds(42));
        traffic.SetAgv(A);
        await service.OnAgvResumedAsync(new AgvResumed(Meta(), Agv), None);

        var assigned = Assert.Single(events.Of<TransportAssigned>());
        Assert.Equal(Now, assigned.RequestedAt);
        Assert.Equal(TimeSpan.FromSeconds(42), assigned.Metadata.OccurredAt - assigned.RequestedAt);
    }

    [Fact]
    public async Task 位置リセットが完了して待機中になったら割り当てる()
    {
        var (service, traffic, _) = await Setup(A);
        traffic.SetAgv(A, AgvState.ResettingPosition);
        await service.RequestTransportAsync(Order(), None);

        traffic.SetAgv(A);
        await service.OnAgvPositionResetCompletedAsync(new AgvPositionResetCompleted(Meta(), Agv), None);

        Assert.Single(traffic.Moves);
    }

    [Fact]
    public async Task 割り当て前の搬送は取りやめられる()
    {
        var (service, traffic, _) = await Setup(A);
        traffic.SetAgv(A, AgvState.EmergencyStopped);
        var id = await service.RequestTransportAsync(Order(), None);

        var cancelled = await service.CancelAsync(id, TransportCancelScope.BeforeAssignment, None);
        traffic.SetAgv(A);
        await service.OnAgvResumedAsync(new AgvResumed(Meta(), Agv), None);

        Assert.Equal(TransportCancelResult.Canceled, cancelled);
        Assert.Empty(traffic.Moves);
    }

    [Fact]
    public async Task 割り当てたあとの搬送は取りやめずにそのまま運ぶ()
    {
        var (service, traffic, _) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);

        var cancelled = await service.CancelAsync(id, TransportCancelScope.BeforeAssignment, None);

        Assert.Equal(TransportCancelResult.AlreadyAssigned, cancelled);
        Assert.Single(traffic.Moves);
    }

    [Fact]
    public async Task 割り当て前だけの取りやめでも知らない搬送は捨てる()
    {
        var (service, _, _) = await Setup(A);

        Assert.Equal(TransportCancelResult.UnknownTransport, await service.CancelAsync(new TransportId(99), TransportCancelScope.BeforeAssignment, None));
    }

    [Fact]
    public async Task 知らない搬送の受け渡しの完了は受け付けない()
    {
        var (service, _, events) = await Setup(A);

        Assert.Equal(TransferCompletionResult.UnknownTransport, await service.ReportTransferCompletedAsync(new TransportId(99), None));
        var unknown = Assert.Single(events.Of<UnknownTransportReported>()); // ログに残して捨てる（画面には出さない）
        Assert.Equal((new TransportId(99), UnknownTransportReport.TransferCompleted), (unknown.Transport, unknown.Report));
        Assert.Empty(events.Of<TransportReportMismatched>());
    }

    // ---- 一時停止・中断・警告 ----

    [Fact]
    public async Task 一時停止中は次のコマンドを出さず再開したら出す()
    {
        var (service, traffic, _) = await Setup(A);
        await service.RequestTransportAsync(Order(), None);
        await service.OnAgvStoppedAsync(new AgvStopped(Meta(), Agv), None);

        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        Assert.Empty(traffic.Lowers);

        await service.OnAgvResumedAsync(new AgvResumed(Meta(), Agv), None);
        Assert.Equal([Agv], traffic.Lowers);
    }

    [Fact]
    public async Task 異常になったら搬送を中断して知らせる()
    {
        var (service, _, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);

        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);

        Assert.Equal(id, Assert.Single(events.Of<TransportInterrupted>()).Transport);
    }

    [Fact]
    public async Task 経路が見つからなければ搬送を中断して知らせる()
    {
        var (service, traffic, events) = await Setup(A);
        traffic.NextMoveResult = MoveResult.NoRoute;

        var id = await service.RequestTransportAsync(Order(), None);

        Assert.Equal(id, Assert.Single(events.Of<TransportInterrupted>()).Transport);
    }

    [Fact]
    public async Task 交通整理が計画に入らないAGVだと断ったら搬送を中断してわけを知らせる()
    {
        var (service, traffic, events) = await Setup(A);
        traffic.NextMoveResult = MoveResult.NotSystemControlled; // 割り当てたあと、マニュアルなどに切り替わった

        var id = await service.RequestTransportAsync(Order(), None);

        Assert.Equal(id, Assert.Single(events.Of<TransportInterrupted>()).Transport);
        var refused = Assert.Single(events.Of<AgvMoveRefused>());
        Assert.Equal((Agv, $"transport:{id}"), (refused.Agv, refused.Metadata.CorrelationId));
    }

    [Fact]
    public async Task 予約が取れずに待つときは警告する()
    {
        var (service, traffic, events) = await Setup(A);
        traffic.NextMoveResult = MoveResult.Waiting;

        await service.RequestTransportAsync(Order(), None);

        var blocked = Assert.Single(events.Of<MoveBlocked>());
        Assert.Equal((Agv, S), (blocked.Agv, blocked.Destination));
    }

    [Fact]
    public async Task 段階と合わない交通整理からの知らせは状態を変えずに知らせる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None); // 搬送元へ移動している途中

        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None); // 搬送元でないパネル

        Assert.Equal(
            [(id, "ToolPlanning", TransportReportKind.CarrierRaised), (id, "ToolPlanning", TransportReportKind.Arrived)],
            events.Of<TransportReportMismatched>().Select(e => (e.Transport, e.Requester, e.Report)));
        Assert.Empty(traffic.Lowers);
    }

    [Fact]
    public async Task 段階と合わない受け渡しの完了は状態を変えずに知らせる()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);

        await service.ReportTransferCompletedAsync(id, None);

        Assert.Equal(TransportReportKind.TransferCompleted, Assert.Single(events.Of<TransportReportMismatched>()).Report);
        Assert.Empty(traffic.Raises);
    }

    [Fact]
    public async Task 段階と合う知らせでは段階と合わないと知らせない()
    {
        var (service, traffic, events) = await Setup(A);
        var id = await LoadedTransport(service, traffic);
        await CompleteTransport(service, traffic, id);

        Assert.Single(events.Of<TransportCompleted>());
        Assert.Empty(events.Of<TransportReportMismatched>());
    }

    [Fact]
    public async Task 搬送をしていないAGVの知らせは段階と合わないと知らせない()
    {
        var (service, _, events) = await Setup(A); // マニュアルでキャリアを上げ下げしたときなど

        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);

        Assert.Empty(events.Of<TransportReportMismatched>());
    }

    [Fact]
    public async Task 中断の知らせにも要求元を入れる()
    {
        var (service, _, events) = await Setup(A);
        await service.RequestTransportAsync(Order(), None);

        await service.OnAgvFaultedAsync(new AgvFaulted(Meta(), Agv), None);

        Assert.Equal("ToolPlanning", Assert.Single(events.Of<TransportInterrupted>()).Requester);
    }

    [Fact]
    public async Task ほかのコンテキストからはインターフェースを通して使える()
    {
        var (service, _, _) = await Setup(A);

        Assert.IsAssignableFrom<IDispatchingService>(service);
    }

    [Fact]
    public async Task 充電残量の通知がまだなくても割り当てる()
    {
        var (service, traffic, _) = await Setup(A);

        await service.RequestTransportAsync(Order(), None);

        Assert.Single(traffic.Moves);
    }
}
