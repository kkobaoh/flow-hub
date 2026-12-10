using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>配車の窓口のテスト：受け渡しが終わらないときの知らせと、受け渡しの許可をいま出してよいか。</summary>
public class DispatchingTransferOverdueTests
{
    // ---- 受け渡しが終わらない（plan.md ST0003） ----

    [Fact]
    public async Task 受け渡しを始めて決めた時間を過ぎても終わらなければ1回知らせてそのまま待つ()
    {
        var time = new FakeTimeProvider(Now);
        var (service, traffic, events) = await Setup(A, time);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);

        time.Advance(TimeSpan.FromMinutes(5) - TimeSpan.FromSeconds(1));
        Assert.Empty(events.Of<TransferOverdue>());
        time.Advance(TimeSpan.FromSeconds(1));
        time.Advance(TimeSpan.FromMinutes(10));

        var overdue = Assert.Single(events.Of<TransferOverdue>());
        Assert.Equal((id, Agv, "station-1", TransferSide.Load, TimeSpan.FromMinutes(5), "ToolPlanning"), (overdue.Transport, overdue.Agv, overdue.Endpoint, overdue.Side, overdue.Waited, overdue.Requester));
        Assert.Equal($"transport:{id}", overdue.Metadata.CorrelationId);

        await service.ReportTransferCompletedAsync(id, None); // 知らせたあとも、終わればふつうに進める
        Assert.Equal([Agv], traffic.Raises);
    }

    [Fact]
    public async Task 決めた時間のうちに受け渡しを終えれば知らせず次の受け渡しは始めから数え直す()
    {
        var time = new FakeTimeProvider(Now);
        var (service, traffic, events) = await Setup(A, time, transferOverdueAfter: TimeSpan.FromMinutes(1));
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        time.Advance(TimeSpan.FromSeconds(50));
        await service.ReportTransferCompletedAsync(id, None);
        traffic.SetAgv(S);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);
        traffic.SetAgv(D, AgvState.Moving);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);

        time.Advance(TimeSpan.FromSeconds(50));
        Assert.Empty(events.Of<TransferOverdue>());
        time.Advance(TimeSpan.FromSeconds(10));

        var overdue = Assert.Single(events.Of<TransferOverdue>());
        Assert.Equal(("device-1", TransferSide.Unload), (overdue.Endpoint, overdue.Side));
    }

    // ---- 知らせたあとの後始末（plan.md FX-10） ----

    [Fact]
    public async Task 受け渡しが終わらないと知らせたらロックを外してから組み立ての後始末を呼ぶ()
    {
        var time = new FakeTimeProvider(Now);
        var (service, _, events) = await Setup(A, time);
        using var _1 = service;
        await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        var overdueWhenCalled = new List<int>();
        service.AttachAfterBackgroundWork(async _ =>
        {
            overdueWhenCalled.Add(events.Of<TransferOverdue>().Count());
            // ロックを持ったまま呼ばれていたら、ここで取れずに時間切れになる
            await Task.Run(service.ListAssignments, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        });

        time.Advance(TimeSpan.FromMinutes(5));
        await service.WhenTimersIdleAsync();

        Assert.Equal([1], overdueWhenCalled);
    }

    [Fact]
    public async Task 決めた時間のうちに受け渡しを終えれば組み立ての後始末を呼ばない()
    {
        var time = new FakeTimeProvider(Now);
        var (service, _, _) = await Setup(A, time);
        using var _1 = service;
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        var calls = 0;
        service.AttachAfterBackgroundWork(_ =>
        {
            calls++;
            return Task.CompletedTask;
        });
        await service.ReportTransferCompletedAsync(id, None);

        time.Advance(TimeSpan.FromMinutes(5));
        await service.WhenTimersIdleAsync();

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task 受け渡しの許可をいま出してよいかを搬送ごとに答える()
    {
        var (service, _, _) = await Setup(A);
        var id = await service.RequestTransportAsync(Order(), None);
        Assert.Equal(TransferReadiness.NotTransferring, service.TransferReadinessOf(id)); // まだ搬送元へ向かっている

        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);

        Assert.Equal(TransferReadiness.Ready, service.TransferReadinessOf(id));
        Assert.Equal(TransferReadiness.NotTransferring, service.TransferReadinessOf(new TransportId(99)));
    }
}
