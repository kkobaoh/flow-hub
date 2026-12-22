using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using Microsoft.Extensions.Time.Testing;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 搬送をまとめて頼む口（<see cref="IDispatchingService.RequestTransportsAsync"/>）のテスト（R17。2026-12-21 にユーザーが決定）。
/// </summary>
public class DispatchingBatchRequestTests
{
    [Fact]
    public async Task まとめて頼んだ搬送は全部を待ち行列に入れてから1回で割り当て番号を頼んだ順に返す()
    {
        // 1件ずつなら、先の搬送に AGV を割り当ててから、急ぎの搬送へ付け替える。まとめれば、はじめから急ぎの搬送に割り当てる
        var (service, traffic, events) = await Setup(A);

        var ids = await service.RequestTransportsAsync(
            [Order(), Order(60) with { Priority = TransportPriority.Rank(1), SourcePanel = CP, SourceEndpoint = "station-2" }], None);

        Assert.Equal(2, ids.Count);
        Assert.True(ids[0].Value < ids[1].Value);
        Assert.Equal(
            [(ids[0], (TransportProgress)new WaitingForAgv()), (ids[1], new AssignedTo(Agv, AssignedTransportStage.MovingToSource, Paused: false))],
            service.ListTransports().Select(t => (t.Transport, t.Progress)));
        Assert.Equal([(ids[1], Agv)], events.Of<TransportAssigned>().Select(a => (a.Transport, a.Agv)));
        Assert.Empty(events.Of<TransportReassigned>());
    }

    [Fact]
    public async Task 空の束は何も受け付けない()
    {
        var (service, _, events) = await Setup(A);

        Assert.Empty(await service.RequestTransportsAsync([], None));
        Assert.Empty(service.ListTransports());
        Assert.Empty(events.Of<TransportAssigned>());
    }

    [Fact]
    public async Task 番号を残せなければ束のどれも受け付けない()
    {
        var traffic = new FakeTraffic();
        traffic.SetAgv(A);
        var service = new DispatchingService(traffic, MapStore(), new RecordingPublisher(), new FakeTimeProvider(Now), new RefusingNumberStore());

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RequestTransportsAsync([Order(), Order()], None));
        Assert.Empty(service.ListTransports());
    }

    /// <summary>次の番号を残せない保存場所。</summary>
    private sealed class RefusingNumberStore : ITransportNumberStore
    {
        public long NextTransportNumber() => 1;

        public void SaveNextTransportNumber(long nextNumber) => throw new InvalidOperationException("残せません");
    }
}
