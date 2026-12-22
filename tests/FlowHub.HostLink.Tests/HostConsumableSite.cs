using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Application;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Map.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// 消耗品のスタンダードのテストの「現場」：本物の消耗品の管理と入れ物の記録（DB に残さない）、配車の代わり、上位の代わり、上位との連携の窓口（消耗品）。
/// プレートの種類 BLADE（ダイシングブレードが使う）と BOARD（どの消耗品の種類も使わない）、ステーション ST0001（受け渡しパネル S1。ダイシングブレードを扱う）、
/// 装置 AA0001（D。プレートの置き場所 2）。プレートを運ぶキャリアの種類は X。入れ物の記録と上位との連携のイベントは、本物と同じ購読で届ける。
/// </summary>
internal sealed class HostConsumableSite : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 16, 9, 0, 0, TimeSpan.Zero);
    public static readonly PlateTypeId Blade = new("BLADE");
    public static readonly PlateTypeId Board = new("BOARD");
    public static readonly StationSerialNumber St1 = new("ST0001");
    public static readonly DeviceSerialNumber Aa1 = new("AA0001");
    public static readonly ContainerPlace St1Place = ContainerPlace.Station(St1);
    public static readonly ContainerPlace Aa1Place = ContainerPlace.Device(Aa1);

    private readonly InProcessEvents _events = new();

    private IEventSubscriptions _subscriptions => _events.Subscriptions;

    private HostConsumableSite(FakeTimeProvider time, HostConsumableSite? previous, HostSystemReporting systemReporting)
    {
        Time = time;
        SystemReporting = systemReporting;
        Sink = previous?.Sink ?? new RecordingSink();
        Commands = previous?.Commands ?? new MemoryContainerCommandRepository();
        Reports = previous?.Reports ?? new MemoryReportRepository();
        Bus = new RecordingBus(_events);
        Consumables = new ConsumablesService(Dispatching, Desk, new NoStations(), new NoUpstream(), Bus, time);
        Consumables.RegisterProcessType(new ProcessTypeId("カット"));
        Consumables.RegisterPlateType(new PlateTypeSettings(Blade, 10));
        Consumables.RegisterPlateType(new PlateTypeSettings(Board, 5));
        Consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, new ProcessTypeId("カット"), new PlateCarriage(Blade)));
        Consumables.RegisterStation(new StationLayout(St1, new PanelId("S1"), [ConsumableKind.DicingBlade]));
        Consumables.RegisterDevice(new DeviceLayout(Aa1, new PanelId("D"), [], PlatePlaces: 2));
    }

    public FakeTimeProvider Time { get; }

    public HostSystemReporting SystemReporting { get; }

    public RecordingBus Bus { get; }

    public FakeDispatching Dispatching { get; } = new();

    public FakeAgvDirectory Agvs { get; } = new();

    public RecordingDesk Desk { get; } = new();

    public ConsumablesService Consumables { get; }

    public ContainerLedger Containers { get; private set; } = null!;

    public RecordingSink Sink { get; }

    public MemoryContainerCommandRepository Commands { get; }

    public MemoryReportRepository Reports { get; }

    public HostReportChannel Channel { get; private set; } = null!;

    public HostConsumableLinkService Link { get; private set; } = null!;

    public static async Task<HostConsumableSite> CreateAsync(CancellationToken cancellationToken, bool carrier = true, HostSystemReporting systemReporting = HostSystemReporting.Reports)
    {
        var site = new HostConsumableSite(new FakeTimeProvider(Start), previous: null, systemReporting);
        if (carrier)
        {
            await site.Consumables.SetPlateCarrierAsync(new CarrierTypeId("X"), cancellationToken);
        }

        await site.OpenAsync(cancellationToken);
        return site;
    }

    /// <summary>再起動したあとの現場：受けた頼みと報告の保存先、上位の代わりは前のものを使い、ほか（入れ物の記録、配車、窓口）は作り直す。</summary>
    public static async Task<HostConsumableSite> RestartAsync(HostConsumableSite previous, CancellationToken cancellationToken)
    {
        var site = new HostConsumableSite(new FakeTimeProvider(previous.Time.GetUtcNow()), previous, previous.SystemReporting);
        await site.Consumables.SetPlateCarrierAsync(new CarrierTypeId("X"), cancellationToken);
        await site.OpenAsync(cancellationToken);
        return site;
    }

    private async Task OpenAsync(CancellationToken cancellationToken)
    {
        Containers = await InMemoryContainers.CreateAsync(Consumables, Dispatching, Desk, Bus, Time, HostLinkTransports.ConsumableRequester, cancellationToken);
        ContainerSubscriptions.Register(_subscriptions, Containers);
        Channel = new HostReportChannel(new HostReportBook(Reports, Sink, Bus, Time, HostLinkSite.DefaultReportSettings));
        await Channel.Book.LoadAsync(cancellationToken);
        Link = new HostConsumableLinkService(Commands, Channel, Containers, Dispatching, Agvs, Time, SystemReporting);
        HostConsumableSubscriptions.Register(_subscriptions, Link);
        await Link.LoadAsync(cancellationToken);
    }

    /// <summary>たまったイベントを届け、報告を送り終えるまで待つ。</summary>
    public async Task SettleAsync(CancellationToken cancellationToken)
    {
        for (var i = 0; i < 5; i++)
        {
            await Bus.FlushAsync(cancellationToken);
            await Channel.WhenIdleAsync();
        }
    }

    /// <summary>イベントを、本物と同じ購読で届ける。</summary>
    public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        await Bus.PublishAsync(integrationEvent, cancellationToken);
        await SettleAsync(cancellationToken);
    }

    public EventMetadata Metadata(TransportId transport) => EventMetadata.CreateRoot($"transport:{transport}", Time);

    /// <summary>配車が、入れ物の受け渡しの許可を頼み、相手（ステーションか装置）が、その入れ物の ID で完了を知らせた。</summary>
    public async Task TransferAsync(TransportId transport, TransferSide side, ContainerPlace partner, ContainerId order, ContainerId reported, CancellationToken cancellationToken)
    {
        await PublishAsync(new TransferPermissionRequested(Metadata(transport), transport, HostLinkTransports.ConsumableRequester, [order.CargoRef], partner.Endpoint, side), cancellationToken);
        await PublishAsync(new TransferReported(Metadata(transport), transport, HostLinkTransports.ConsumableRequester, partner.Partner, side, new ContainerTransferred(reported)), cancellationToken);
    }

    /// <summary>上位に届いた報告の中身（届いた順）。</summary>
    public IReadOnlyList<HostReportContent> Received => [.. Sink.Received.Select(r => r.Content)];

    public void Dispose()
    {
        Link.Dispose();
        Channel.Dispose();
        Containers.Dispose();
        Consumables.Dispose();
    }

    /// <summary>入れ物の受け渡しの許可を覚える、受け渡しの窓口の代わり（完了は、テストがイベントで届ける）。</summary>
    internal sealed class RecordingDesk : ITransferDesk
    {
        public List<(TransferPartner Partner, TransportId Transport, TransferSide Side, TransferContents Contents)> Grants { get; } = [];

        public Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken)
        {
            Grants.Add((partner, transport, side, contents));
            return Task.CompletedTask;
        }

        public Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class NoStations : IStationGateway
    {
        public Task RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateOrder> orders, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<ConsumableId>> PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NoUpstream : IUpstreamGateway
    {
        public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task NotifySetupErrorAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}

/// <summary>受けた入れ物の頼みを、メモリーに残す（再起動しても残る）。</summary>
internal sealed class MemoryContainerCommandRepository : IHostContainerCommandRepository
{
    public Dictionary<HostCommandId, HostContainerCommand> Saved { get; } = [];

    public Task<IReadOnlyList<HostContainerCommand>> LoadAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<HostContainerCommand>>([.. Saved.Values]);

    public Task SaveAsync(HostContainerCommand command, CancellationToken cancellationToken)
    {
        Saved[command.Request.Command] = command;
        return Task.CompletedTask;
    }

    public Task DeleteAsync(IReadOnlyCollection<HostCommandId> commands, CancellationToken cancellationToken)
    {
        foreach (var command in commands)
        {
            Saved.Remove(command);
        }

        return Task.CompletedTask;
    }
}
