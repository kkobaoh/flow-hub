using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 配車の窓口（<see cref="DispatchingService"/>）のテストの、共通の準備。1台の AGV（AG0001）と、小さなマップを使う。
/// 主題ごとに分けたテストのクラスが、<c>using static</c> で使う。
/// </summary>
internal static class DispatchingServiceFixture
{
    public static readonly AgvSerialNumber Agv = FakeTraffic.SingleAgv;
    public static readonly CarrierTypeId CarrierX = new("X");
    public static readonly PanelId A = new("A");
    public static readonly PanelId S = new("S");
    public static readonly PanelId D = new("D");
    public static readonly PanelId CP = new("CP");
    public static readonly DateTimeOffset Now = new(2026, 11, 17, 9, 0, 0, TimeSpan.Zero);
    public static readonly CancellationToken None = CancellationToken.None;

    /// <summary>
    /// A（通常）につながる、S（ステーションの受け渡し）、D（装置の受け渡し）、CP（充電ピンのある待機パネル）。
    /// </summary>
    public static IMapEditor MapStore() =>
        TestSetup.PublishedMap(
            [
                new Panel(A, PanelType.Normal, false),
                new Panel(S, PanelType.Transfer, false),
                new Panel(D, PanelType.Transfer, false),
                new Panel(CP, PanelType.Standby, true),
            ],
            [
                new Connection(A, S, 800, new Heading(0), false),
                new Connection(A, D, 800, new Heading(90), false),
                new Connection(A, CP, 800, new Heading(180), false),
            ]);

    public static TransportOrder Order(int neededInMinutes = 10) => new(
        Requester: "ToolPlanning",
        CargoRefs: ["C-1"],
        SourcePanel: S,
        SourceEndpoint: "station-1",
        DestinationPanel: D,
        DestinationEndpoint: "device-1",
        Carrier: CarrierX,
        Priority: TransportPriority.Unranked,
        NeededBy: Now.AddMinutes(neededInMinutes));

    public static EventMetadata Meta() => TestSetup.Meta(Now);

    public static async Task<(DispatchingService Service, FakeTraffic Traffic, RecordingPublisher Events)> Setup(PanelId agvAt, FakeTimeProvider? time = null, TimeSpan? transferOverdueAfter = null, int finishedTransportsKept = 1000)
    {
        var traffic = new FakeTraffic();
        traffic.SetAgv(agvAt);
        var events = new RecordingPublisher();
        var service = new DispatchingService(traffic, MapStore(), events, time ?? new FakeTimeProvider(Now))
        {
            TransferOverdueAfter = transferOverdueAfter ?? TimeSpan.FromMinutes(5),
            FinishedTransportsKept = finishedTransportsKept,
        };
        service.RegisterAgv(Agv, CarrierX, goChargeBelowPercent: 20, resumeAtPercent: 80);
        await TestSetup.ReportFullBatteryAsync(service, Agv, Now); // 充電残量がわかっている AGV にする
        return (service, traffic, events);
    }

    /// <summary>搬送を頼み、搬送元の受け渡しを終えてキャリアを上げるところまで進める。</summary>
    public static async Task<TransportId> LoadedTransport(DispatchingService service, FakeTraffic traffic)
    {
        var id = await service.RequestTransportAsync(Order(), None);
        await AdvanceToLoaded(service, traffic, id);
        return id;
    }

    /// <summary>頼んだ搬送を、搬送元の受け渡しを終えてキャリアを上げるところまで進める（頼むところは済んでいる）。</summary>
    public static async Task AdvanceToLoaded(DispatchingService service, FakeTraffic traffic, TransportId id)
    {
        traffic.SetAgv(S);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        traffic.SetAgv(S, AgvState.Idle, carrierRaised: false);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.ReportTransferCompletedAsync(id, None);
        traffic.SetAgv(S, AgvState.Idle, carrierRaised: true);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);
    }

    /// <summary>AGV 自身を搬送元にした搬送を頼み、受け付けた搬送を返す（断られたら、テストの準備の誤りとして例外）。</summary>
    public static async Task<TransportId> RequestFromAgvAsync(this DispatchingService service, AgvTransportOrder order, CancellationToken cancellationToken) =>
        await service.RequestTransportFromAgvAsync(order, cancellationToken) switch
        {
            AgvTransportRequestResult.Requested requested => requested.Transport,
            var other => throw new InvalidOperationException($"AGV 自身を搬送元にした搬送を断られました（{other}）。"),
        };

    /// <summary>搬送を最後まで進める。</summary>
    public static async Task CompleteTransport(DispatchingService service, FakeTraffic traffic, TransportId id)
    {
        traffic.SetAgv(D, AgvState.Moving);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, D), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        await service.ReportTransferCompletedAsync(id, None);
        traffic.SetAgv(D);
        await service.OnCarrierRaisedAsync(new CarrierRaised(Meta(), Agv), None);
    }
}
