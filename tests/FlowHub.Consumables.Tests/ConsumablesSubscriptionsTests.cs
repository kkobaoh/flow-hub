using FlowHub.Map.Contracts;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

public class ConsumablesSubscriptionsTests
{
    private static readonly DateTimeOffset FixedNow = new(2026, 11, 17, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task 配車の搬送の許可の依頼を購読して許可を出す()
    {
        var transfers = new RecordingTransferDesk();
        using var service = ConsumablesFixture.Create(transfers: transfers, time: new FakeTimeProvider(FixedNow));
        service.RegisterStation(new StationLayout(new StationSerialNumber("S1"), new Map.Contracts.PanelId("S"), [ConsumableKind.GrinderWheel]));
        var subscriptions = new EventSubscriptions();
        ConsumablesSubscriptions.Register(subscriptions, service);
        var bus = new InProcessEventBus(subscriptions);

        await bus.PublishAsync(
            new TransferPermissionRequested(
                EventMetadata.Start("test", new FakeTimeProvider(FixedNow)), new TransportId(1), ConsumablesService.Requester, ["C-1"], "station:S1", TransferSide.Load),
            CancellationToken.None);
        await bus.FlushAsync(CancellationToken.None);

        Assert.Equal([new TransportId(1)], transfers.StationGrants.Select(g => g.Transport));
        Assert.Equal([typeof(TransferPermissionRequested), typeof(TransportCanceled), typeof(TransferReported)], subscriptions.SubscribedEventTypes);
    }

    // ---- 受け渡しの完了（受け渡す相手 Equipment から） ----

    private static readonly StationSerialNumber Station = new("S1");
    private static readonly ConsumableId C1 = new("C-1");
    private static readonly TransportId Transport1 = new(1);

    /// <summary>消耗品でない中身（ほかのコンテキストの受け渡しの中身の代わり）。</summary>
    private sealed record OtherTransferred : TransferredItems;

    /// <summary>ステーション S1 に C-1 があり、搬送 1 でステーションから積み込む許可を出したところまで進める。</summary>
    private static async Task<(ConsumablesService Service, NoDispatching Dispatching)> GrantedAsync()
    {
        var dispatching = new NoDispatching();
        var service = ConsumablesFixture.Create(dispatching: dispatching, time: new FakeTimeProvider(FixedNow));
        service.RegisterStation(new StationLayout(Station, new Map.Contracts.PanelId("S"), [ConsumableKind.GrinderWheel]));
        service.RegisterProcessType(new ProcessTypeId("P"));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, new ProcessTypeId("P"), new CarrierCarriage(new CarrierTypeId("X"), 2)));
        service.RegisterConsumable(C1, new VarietyId("A"), ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
        await service.OnTransferPermissionRequestedAsync(
            new TransferPermissionRequested(
                EventMetadata.Start("test", new FakeTimeProvider(FixedNow)), Transport1, ConsumablesService.Requester, [C1.Value], "station:S1", TransferSide.Load),
            CancellationToken.None);
        return (service, dispatching);
    }

    private static TransferReported Reported(string requester, TransferredItems transferred) =>
        new(EventMetadata.Start("test", new FakeTimeProvider(FixedNow)), Transport1, requester, TransferPartner.Station(Station), TransferSide.Load, transferred);

    [Fact]
    public async Task ほかの要求元が許可を出した受け渡しの完了は扱わず消耗品の管理のものは所在を変えて配車に伝える()
    {
        var (service, dispatching) = await GrantedAsync();
        using var disposing = service;
        var subscriber = new TransferReportedSubscriber(service);

        // 搬送の番号が同じでも、要求元がほかのコンテキストなら扱わない（中身が消耗品でなくても、失敗にしない）
        await subscriber.HandleAsync(Reported("works", new OtherTransferred()), CancellationToken.None);
        await subscriber.HandleAsync(Reported("works", new ConsumablesTransferred([C1])), CancellationToken.None);

        Assert.Equal(new AtStation(Station), service.GetConsumable(C1).Location);
        Assert.Empty(dispatching.TransferCompleted);

        await subscriber.HandleAsync(Reported(ConsumablesService.Requester, new ConsumablesTransferred([C1])), CancellationToken.None);

        Assert.Equal(new OnAgv(Transport1), service.GetConsumable(C1).Location);
        Assert.Equal([Transport1], dispatching.TransferCompleted);
    }

    [Fact]
    public async Task 受け渡しの窓口が同じ完了を届け直しても重なりとして捨てる()
    {
        var (service, dispatching) = await GrantedAsync();
        using var disposing = service;
        var subscriber = new TransferReportedSubscriber(service);

        await subscriber.HandleAsync(Reported(ConsumablesService.Requester, new ConsumablesTransferred([C1])), CancellationToken.None);
        await subscriber.HandleAsync(Reported(ConsumablesService.Requester, new ConsumablesTransferred([C1])), CancellationToken.None); // 届け直し

        Assert.Equal(new OnAgv(Transport1), service.GetConsumable(C1).Location);
        Assert.Equal([Transport1], dispatching.TransferCompleted); // 配車に伝えるのは1回
    }

    [Fact]
    public async Task 積み込みの完了が降ろしの許可のあとに届け直されても降ろしの完了として扱わない()
    {
        var (service, dispatching) = await GrantedAsync();
        using var disposing = service;
        var subscriber = new TransferReportedSubscriber(service);
        await subscriber.HandleAsync(Reported(ConsumablesService.Requester, new ConsumablesTransferred([C1])), CancellationToken.None);
        await service.OnTransferPermissionRequestedAsync(
            new TransferPermissionRequested(
                EventMetadata.Start("test", new FakeTimeProvider(FixedNow)), Transport1, ConsumablesService.Requester, [C1.Value], "station:S1", TransferSide.Unload),
            CancellationToken.None);

        await subscriber.HandleAsync(Reported(ConsumablesService.Requester, new ConsumablesTransferred([C1])), CancellationToken.None); // 積み込みの完了の届け直し

        Assert.Equal(new OnAgv(Transport1), service.GetConsumable(C1).Location); // まだ降ろしていない
        Assert.Equal([Transport1], dispatching.TransferCompleted);

        await subscriber.HandleAsync(Reported(ConsumablesService.Requester, new ConsumablesTransferred([C1])) with { Side = TransferSide.Unload }, CancellationToken.None);

        Assert.Equal(new AtStation(Station), service.GetConsumable(C1).Location);
        Assert.Equal([Transport1, Transport1], dispatching.TransferCompleted);
    }

    [Fact]
    public async Task 中断のあとに完了が届いた搬送の取りやめは配車が所在不明と言わなければ所在不明にしない()
    {
        var (service, _) = await GrantedAsync();
        using var disposing = service;
        await new TransferReportedSubscriber(service).HandleAsync(Reported(ConsumablesService.Requester, new ConsumablesTransferred([C1])), CancellationToken.None);

        // 配車は、受け渡しは済んだと記録したので、積んだまま止まったとして取りやめを知らせる（所在不明ではない）
        await new TransportCanceledSubscriber(service).HandleAsync(
            new TransportCanceled(EventMetadata.Start("test", new FakeTimeProvider(FixedNow)), Transport1, ConsumablesService.Requester, new AgvSerialNumber("AG0001"), Loaded: true, CargoLost: false),
            CancellationToken.None);

        Assert.Equal(new OnAgv(Transport1), service.GetConsumable(C1).Location);
    }

    [Fact]
    public async Task 消耗品の受け渡しの完了に消耗品でない中身が届いたら例外にして所在を変えない()
    {
        var (service, dispatching) = await GrantedAsync();
        using var disposing = service;
        var subscriber = new TransferReportedSubscriber(service);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => subscriber.HandleAsync(Reported(ConsumablesService.Requester, new OtherTransferred()), CancellationToken.None));

        Assert.Equal(new AtStation(Station), service.GetConsumable(C1).Location);
        Assert.Empty(dispatching.TransferCompleted);
    }
}
