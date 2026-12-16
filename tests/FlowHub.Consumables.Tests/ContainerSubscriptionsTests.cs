using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

/// <summary>入れ物の記録の購読と、窓口を作る入り口（消耗品のスタンダード）。</summary>
public sealed class ContainerSubscriptionsTests
{
    private const string Requester = "hostlink-consumables";
    private static readonly ContainerId P1 = new("P-1");
    private static readonly PlateTypeId Blade = new("BLADE");
    private static readonly StationSerialNumber Station = new("ST0001");
    private static readonly TransportId T1 = new(1);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 配車の許可の頼みと受け渡しの完了と取りやめを購読して入れ物の受け渡しを進める()
    {
        var time = new FakeTimeProvider(ConsumablesFixture.Start);
        var dispatching = new NoDispatching();
        var desk = new RecordingTransferDesk();
        using var consumables = ConsumablesFixture.Create(time: time);
        consumables.RegisterProcessType(new ProcessTypeId("カット"));
        consumables.RegisterPlateType(new PlateTypeSettings(Blade, 10));
        consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, new ProcessTypeId("カット"), new PlateCarriage(Blade)));
        consumables.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.DicingBlade]));
        using var ledger = await InMemoryContainers.CreateAsync(consumables, dispatching, desk, new IgnoringPublisher(), time, Requester, Token);
        var subscriptions = new EventSubscriptions();
        ContainerSubscriptions.Register(subscriptions, ledger);
        var bus = new InProcessEventBus(subscriptions);
        await ledger.RegisterFoundAsync(P1, Blade, ContainerPlace.Station(Station), Token);

        await bus.PublishAsync(new TransferPermissionRequested(EventMetadata.Start("t", time), T1, Requester, [P1.CargoRef], "station:ST0001", TransferSide.Load), Token);
        await bus.FlushAsync(Token);
        await bus.PublishAsync(new TransferReported(EventMetadata.Start("t", time), T1, Requester, TransferPartner.Station(Station), TransferSide.Load, new ContainerTransferred(P1)), Token);
        await bus.FlushAsync(Token);

        Assert.Single(desk.All);
        Assert.Equal(new ContainerInAgv(T1), Assert.Single(ledger.Containers()).Location);
        Assert.Equal([typeof(TransferPermissionRequested), typeof(TransferReported), typeof(TransportCanceled)], subscriptions.SubscribedEventTypes);

        // 窓口は、消耗品の管理の構成から、入れ物を運ぶために要る写しを作る
        Assert.Equal(new ContainerSetup([Blade], PlateCarrier.NotSet, [new ContainerSite(ContainerPlace.Station(Station), new PanelId("S"), [Blade])]), ledger.Setup());
    }
}
