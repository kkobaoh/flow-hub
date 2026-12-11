using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.WorkPlanning.Application;
using FlowHub.WorkPlanning.Contracts;
using FlowHub.Works;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.WorkPlanning.Tests;

/// <summary>
/// テストの「現場」を組む小道具：装置とローダーの登録、ワークの設定、ワークの記録、配車の代わり、ワークの搬送計画。
/// ローダー LD0001（受け渡しパネル L1。そのままで入庫、フレームで出庫、置ける数 2）、装置 FR0001（P1。そのまま → フレーム）と DC0001（P2。フレーム → フレーム）、
/// レシピ R1（FR0001 → DC0001）、サイズ 12インチ。ワーク W-1 を入庫し、R1 を優先度 2 で指定してある（そのままの形。運ぶ先の候補は FR0001）。
/// </summary>
internal sealed class WorkPlanningSite
{
    public static readonly LoaderSerialNumber Ld1 = new("LD0001");
    public static readonly DeviceSerialNumber Fr1 = new("FR0001"); // そのまま → フレーム
    public static readonly DeviceSerialNumber Dc1 = new("DC0001"); // フレーム → フレーム
    public static readonly WorkId W1 = new("W-1");

    /// <summary>装置とローダーを置ける受け渡しパネル（P3 と P4 は、テストが装置を足すときに使う）。</summary>
    private static readonly HashSet<PanelId> Panels = [new("P1"), new("P2"), new("P3"), new("P4"), new("L1")];

    private readonly WorkTransferService _transfers;
    private readonly InProcessEventBus _bus;

    private WorkPlanningSite(
        WorkPlanningService service, IWorkLedger ledger, IWorkSettings settings, IEquipmentRegistry equipment, FakeDispatching dispatching, RecordingPublisher events, FakeTimeProvider time)
    {
        Service = service;
        Ledger = ledger;
        Settings = settings;
        Equipment = equipment;
        Dispatching = dispatching;
        Events = events;
        Time = time;

        // 配車とのあいだのイベント（受け渡しの許可、スタート）は、本物と同じ購読で届ける。ワークの管理と搬送計画が出すイベントは、Events に覚えるだけ
        _transfers = InMemoryWorks.CreateTransfers(ledger, Partners, Partners, dispatching, events, time);
        var subscriptions = new EventSubscriptions();
        WorksSubscriptions.Register(subscriptions, _transfers);
        WorkPlanningSubscriptions.Register(subscriptions, service);
        _bus = new InProcessEventBus(subscriptions);
    }

    public WorkPlanningService Service { get; }

    public IWorkLedger Ledger { get; }

    public IWorkSettings Settings { get; }

    public IEquipmentRegistry Equipment { get; }

    public FakeDispatching Dispatching { get; }

    public RecordingPublisher Events { get; }

    public FakeTimeProvider Time { get; }

    /// <param name="carriers">ワークを運ぶキャリアの種類を決めておくか（そのまま bare-carrier、フレーム frame-carrier）。</param>
    public static async Task<WorkPlanningSite> CreateAsync(DateTimeOffset start, bool carriers, CancellationToken cancellationToken)
    {
        var time = new FakeTimeProvider(start);
        var equipment = InMemoryEquipment.Create();
        var settings = InMemoryWorks.Create(equipment);
        var events = new RecordingPublisher();
        var ledger = InMemoryWorks.CreateLedger(settings, events, time);
        var dispatching = new FakeDispatching();
        var site = new WorkPlanningSite(new WorkPlanningService(ledger, settings, equipment, dispatching, events, time), ledger, settings, equipment, dispatching, events, time);

        await site.AddDeviceAsync(Fr1, new PanelId("P1"), WorkForm.Bare, WorkForm.Framed, cancellationToken);
        await site.AddDeviceAsync(Dc1, new PanelId("P2"), WorkForm.Framed, WorkForm.Framed, cancellationToken);
        await settings.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), Panels, cancellationToken);
        await settings.AddRecipeAsync(new Recipe(new RecipeId("R1"), [Step(Fr1), Step(Dc1)]), cancellationToken);
        await settings.AddSizeAsync(new WorkSizeId("12インチ"), cancellationToken);
        if (carriers)
        {
            await settings.SetCarrierAsync(WorkForm.Bare, new CarrierTypeId("bare-carrier"), cancellationToken);
            await settings.SetCarrierAsync(WorkForm.Framed, new CarrierTypeId("frame-carrier"), cancellationToken);
        }

        await site.EnterAsync(W1, new RecipeId("R1"), WorkPriority.Rank(2), cancellationToken);
        return site;
    }

    /// <summary>その装置だけの工程（1台なら）か、どの装置でもよい工程（デバイスデータの名前は d）。</summary>
    public static RecipeStep Step(params DeviceSerialNumber[] devices) => new([.. devices.Select(d => new RecipeStepDevice(d, new DeviceDataName("d")))]);

    /// <summary>装置を登録して、ワークの設定を決める（持てる数 1。装置の種類は、シリアルナンバーの頭の2文字）。</summary>
    public async Task AddDeviceAsync(DeviceSerialNumber device, PanelId panel, WorkForm input, WorkForm output, CancellationToken cancellationToken)
    {
        Assert.Equal(RegistrationResult.Saved, await Equipment.AddAsync(new DeviceRegistration(device, panel, new DeviceKind(device.Value[..2])), Panels, cancellationToken));
        Assert.Equal(WorkSettingChangeResult.Saved, await Settings.AddDeviceSettingAsync(new DeviceWorkSetting(device, input, output, 1), cancellationToken));
    }

    /// <summary>ローダー LD0001 にワークを入庫し、レシピ・サイズ（12インチ）・優先度を指定する。</summary>
    public async Task EnterAsync(WorkId work, RecipeId recipe, WorkPriority priority, CancellationToken cancellationToken)
    {
        Assert.IsType<WorkEntered>(await Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(work), cancellationToken));
        Assert.Equal(DesignationResult.Designated, await Ledger.DesignateAsync(work, recipe, new WorkSizeId("12インチ"), priority, cancellationToken));
    }

    /// <summary>配車からのイベントを、本物と同じ購読で届ける。</summary>
    public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        await _bus.PublishAsync(integrationEvent, cancellationToken);
        await _bus.FlushAsync(cancellationToken);
    }

    /// <summary>
    /// 頼んだ搬送を運び終える：搬送元で積み、搬送先で降ろし（どちらも、配車が許可を頼み、相手が完了を知らせる）、搬送の完了を搬送計画に届ける。
    /// 装置で降ろしたワークは、加工中になる。
    /// </summary>
    public async Task CarryAsync(TransportId transport, TransportOrder order, CancellationToken cancellationToken)
    {
        foreach (var side in new[] { TransferSide.Load, TransferSide.Unload })
        {
            await RequestPermissionAsync(transport, order, side, cancellationToken);
            Assert.Equal(WorkTransferReportResult.Recorded, await ReportCompletedAsync(transport, side, cancellationToken));
        }

        await PublishAsync(new TransportCompleted(Metadata(transport), transport, WorkTransports.Requester), cancellationToken);
    }

    /// <summary>記録にあるワークの、変わらない内部の番号。</summary>
    public WorkNumber NumberOf(WorkId work) => Ledger.Works().Single(w => w.Id == work).Number;

    /// <summary>装置とローダーの代わり（受け取った許可と、加工のリクエストを覚える）。</summary>
    public AcceptingPartners Partners { get; } = new();

    /// <summary>配車が、頼んだ搬送の搬送元（積む）か搬送先（降ろす）で、受け渡しの許可を頼む。</summary>
    public Task RequestPermissionAsync(TransportId transport, TransportOrder order, TransferSide side, CancellationToken cancellationToken) =>
        PublishAsync(
            new TransferPermissionRequested(Metadata(transport), transport, order.Requester, order.CargoRefs, side == TransferSide.Load ? order.SourceEndpoint : order.DestinationEndpoint, side),
            cancellationToken);

    /// <summary>相手が、受け取った許可のワークの ID で、受け渡しの完了を知らせる（許可を受け取っていなければ、テストの失敗）。</summary>
    public Task<WorkTransferReportResult> ReportCompletedAsync(TransportId transport, TransferSide side, CancellationToken cancellationToken)
    {
        var granted = Assert.Single(Partners.Grants, g => g.Transport == transport && g.Side == side);
        return _transfers.ReportTransferCompletedAsync(transport, granted.Work, cancellationToken);
    }

    private EventMetadata Metadata(TransportId transport) => EventMetadata.Start($"transport:{transport}", Time);
}
