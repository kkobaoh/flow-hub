using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>配車の窓口のテスト：運べる AGV がいない搬送の知らせ。</summary>
public class DispatchingUnassignableTests
{
    // ---- 運べる AGV がいない搬送（原則5。plan.md PR-15） ----

    [Fact]
    public async Task キャリアの合うAGVがいない搬送は待ちはじめに1回だけ知らせる()
    {
        var (service, _, events) = await Setup(A);

        var id = await service.RequestTransportAsync(Order() with { Carrier = new CarrierTypeId("Y") }, None);
        await service.RequestTransportAsync(Order() with { Carrier = new CarrierTypeId("Y") }, None); // 割り当てをやり直しても、同じ搬送はもう知らせない

        var noticed = events.Of<TransportUnassignable>().ToArray();
        Assert.Equal(2, noticed.Length);
        Assert.Equal((id, UnassignableReason.NoAgvForCarrier, new CarrierTypeId("Y"), S), (noticed[0].Transport, noticed[0].Reason, noticed[0].Carrier, noticed[0].Source));
        Assert.NotEqual(noticed[0].Transport, noticed[1].Transport);
    }

    [Fact]
    public async Task 空いているAGVが向きのせいで搬送元へ行けないときは経路がないと知らせる()
    {
        // マップの上ではつながっていても、移動コスト（向きも含めて求める）で行けなければ、経路がない（AS-4）
        var (service, traffic, events) = await Setup(A);
        traffic.Unreachable.Add(S);

        var id = await service.RequestTransportAsync(Order(), None);

        var noticed = Assert.Single(events.Of<TransportUnassignable>());
        Assert.Equal((id, UnassignableReason.NoRoute), (noticed.Transport, noticed.Reason));
        Assert.Empty(traffic.Moves);
    }

    [Fact]
    public async Task 割り当てたら搬送があると交通整理に知らせ終えたら搬送がなくなったと知らせる()
    {
        // 搬送のある AGV を、交通整理が「行き先のない AGV」として待機パネルへどかさないように（着いてからキャリアを下げるまでの間など）
        var (service, traffic, _) = await Setup(A);

        var id = await LoadedTransport(service, traffic); // 割り当てて、搬送元で積み込んだ
        Assert.Equal([(Agv, true)], traffic.TransportHolds);

        await CompleteTransport(service, traffic, id);
        Assert.Equal([(Agv, true), (Agv, false)], traffic.TransportHolds);
    }

    [Fact]
    public async Task 割り当てて搬送元へ動かすときは搬送があることの知らせと動かすのを1回で頼む()
    {
        // 全台の経路の計画を、割り当て1件ごとに2回立て直さないため（tests/FlowHub.PerformanceTests/README.md「在庫が変わったときの続きの処理」）
        var (service, traffic, _) = await Setup(A);

        await service.RequestTransportAsync(Order(), None);

        Assert.Equal([(Agv, S)], traffic.TransportMoves);
        Assert.Equal([(Agv, true)], traffic.TransportHolds); // 搬送があることは、知らせている（移動と一緒に）
    }

    [Fact]
    public async Task AGVが空くのを待っているだけのときは知らせない()
    {
        var (service, _, events) = await Setup(A);

        await service.RequestTransportAsync(Order(), None); // AG0001 に割り当てる
        await service.RequestTransportAsync(Order(), None); // AG0001 が空くのを待つ

        Assert.Empty(events.Of<TransportUnassignable>());
    }
}
