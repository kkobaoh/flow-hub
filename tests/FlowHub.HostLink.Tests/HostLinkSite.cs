using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Application;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Works;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// テストの「現場」：本物のワークの管理（DB に残さない）と受け渡す相手の登録、配車の代わり、上位の代わり、上位との連携の窓口。
/// ローダー LD0001（受け渡しパネル L1。そのままで入庫、フレームで出庫）、装置 FR0001（P1。そのまま → フレーム）と DC0001（P2。フレーム → フレーム）。
/// キャリアの種類は、そのまま bare-carrier、フレーム frame-carrier。ワークの管理と上位との連携のイベントは、本物と同じ購読で届ける。
/// </summary>
internal sealed class HostLinkSite : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    public static readonly LoaderSerialNumber Ld1 = new("LD0001");
    public static readonly DeviceSerialNumber Fr1 = new("FR0001");
    public static readonly DeviceSerialNumber Dc1 = new("DC0001");
    private static readonly HashSet<PanelId> Panels = [new("P1"), new("P2"), new("L1")];

    private readonly InProcessEvents _events = new();

    private IEventSubscriptions _subscriptions => _events.Subscriptions;
    private readonly List<IDisposable> _owned = [];

    private HostLinkSite(EarlyTimerTime time, HostLinkSite? previous, HostLinkMode mode)
    {
        Time = time;
        Mode = mode;
        Sink = previous?.Sink ?? new RecordingSink();
        Heard = previous?.Heard ?? new MemoryEquipmentRepository();
        Processes = previous?.Processes ?? new MemoryProcessRepository();
        Commands = previous?.Commands ?? new MemoryCommandRepository();
        Reports = previous?.Reports ?? new MemoryReportRepository();
        Bus = new RecordingBus(_events);
        Equipment = InMemoryEquipment.Create();
        Settings = InMemoryWorks.Create(Equipment);
        Ledger = InMemoryWorks.CreateLedger(Settings, Bus, time);
        Transfers = WorkTransfers.Create(Ledger, Partners, Partners, Dispatching, Bus, time, new HostDirectedTransports(HostLinkTransports.WorkRequester));
        WorksSubscriptions.Register(_subscriptions, Transfers);
        _owned.Add(Transfers);
    }

    public EarlyTimerTime Time { get; }

    public RecordingBus Bus { get; }

    public IEquipmentRegistry Equipment { get; }

    public IWorkSettings Settings { get; }

    public IWorkLedger Ledger { get; }

    public WorkTransferService Transfers { get; }

    public FakeDispatching Dispatching { get; } = new();

    /// <summary>交通整理の代わり（AGV の一覧）。</summary>
    public FakeAgvDirectory Agvs { get; } = new();

    public AcceptingPartners Partners { get; } = new();

    public RecordingSink Sink { get; }

    public MemoryCommandRepository Commands { get; }

    public MemoryReportRepository Reports { get; }

    /// <summary>装置とローダーの知らせの覚えの保存先（再起動しても残る）。</summary>
    public MemoryEquipmentRepository Heard { get; }

    /// <summary>時間の実績の保存先（再起動しても残る）。</summary>
    public MemoryProcessRepository Processes { get; }

    /// <summary>配車の、寄せておく頼みの口の代わり。</summary>
    public FakeApproaches Approaches { get; } = new();

    /// <summary>先回りの決めごと（5 分過ぎたらやめる、10 秒ごとに見直す、待った時間の記録は 30 日残す）。</summary>
    public static HostPrepositionSettings PrepositionSettings { get; } = new(TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(10), TimeSpan.FromDays(30));

    /// <summary>頼みを待たせる決めごと（待たせる期限は、頼みを受けてから 30 分）。</summary>
    public static HostHoldSettings HoldSettings { get; } = new(TimeSpan.FromMinutes(30));

    /// <summary>ワークの搬送のモード（スタンダードかコネクテッド）。</summary>
    public HostLinkMode Mode { get; }

    private HostReportBook? _book;

    /// <summary>上位との連携の窓口。</summary>
    public HostWorkLinkService Link { get; private set; } = null!;

    public static Task<HostLinkSite> CreateAsync(CancellationToken cancellationToken, bool carriers = true, HostLinkMode mode = HostLinkMode.Standard) =>
        CreateAsync(previous: null, carriers, mode, [], cancellationToken);

    /// <summary>
    /// コネクテッドの現場。<paramref name="sendsBoth"/> の装置は、「受け入れできる」も「加工が終わった」も送る装置
    /// （どちらの知らせも、前に受けたことがある。今は、受け入れできるとは知らせておらず、加工が終わったワークもない）。
    /// </summary>
    public static Task<HostLinkSite> CreateConnectedAsync(CancellationToken cancellationToken, params DeviceSerialNumber[] sendsBoth) =>
        CreateAsync(previous: null, carriers: true, HostLinkMode.Connected, sendsBoth, cancellationToken);

    /// <summary>
    /// 再起動したあとの現場：受けた頼みと報告の保存先、上位の代わりは前のものを使い、ほか（ワークの記録、配車、窓口）は作り直す
    /// （配車の搬送は、再起動で残らない）。時刻は、前の現場の続きから。
    /// </summary>
    public static Task<HostLinkSite> RestartAsync(HostLinkSite previous, CancellationToken cancellationToken, HostLinkMode? mode = null) =>
        CreateAsync(previous, carriers: true, mode ?? previous.Mode, [], cancellationToken);

    private static async Task<HostLinkSite> CreateAsync(
        HostLinkSite? previous, bool carriers, HostLinkMode mode, IReadOnlyList<DeviceSerialNumber> sendsBoth, CancellationToken cancellationToken)
    {
        var site = new HostLinkSite(new EarlyTimerTime(previous?.Time.GetUtcNow() ?? Start), previous, mode) { ReportSettings = previous?.ReportSettings ?? DefaultReportSettings };
        await site.AddDeviceAsync(Fr1, "P1", WorkForm.Bare, WorkForm.Framed, cancellationToken);
        await site.AddDeviceAsync(Dc1, "P2", WorkForm.Framed, WorkForm.Framed, cancellationToken);
        Assert.Equal(
            WorkSettingChangeResult.Saved,
            await site.Settings.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1"), new LoaderKind("LD")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), Panels, cancellationToken));
        if (carriers)
        {
            await site.Settings.SetCarrierAsync(WorkForm.Bare, new CarrierTypeId("bare-carrier"), cancellationToken);
            await site.Settings.SetCarrierAsync(WorkForm.Framed, new CarrierTypeId("frame-carrier"), cancellationToken);
        }

        foreach (var device in sendsBoth)
        {
            await site.Heard.SaveAsync(new HostHeardEquipment(WorkAcceptor.Device(device), HostHeardSignals.Both, HostAcceptance.NotOpen, []), cancellationToken);
        }

        await site.OpenLinkAsync(cancellationToken);
        return site;
    }

    /// <summary>上位との連携の窓口を開く（残してある頼みと報告を読む）。</summary>
    private async Task OpenLinkAsync(CancellationToken cancellationToken)
    {
        _book = new HostReportBook(Reports, Sink, Bus, Time, ReportSettings);
        Link = new HostWorkLinkService(Commands, Heard, Processes, _book, Ledger, Ledger, Settings, Equipment, Dispatching, Approaches, Agvs, Bus, Time, PrepositionSettings, HoldSettings, Mode);
        HostWorkLinkSubscriptions.Register(_subscriptions, Link);
        await _book.LoadAsync(cancellationToken); // 本物の組み立てと同じく、帳面は窓口より先に読み、窓口のあとで閉じる
        await Link.LoadAsync(cancellationToken);
    }

    /// <summary>報告の帳面の決めごと（上限 100 件、送り直しは 1 分ごと、返事を待つのは 10 秒）。</summary>
    public HostReportSettings ReportSettings { get; private init; } = DefaultReportSettings;

    public static HostReportSettings DefaultReportSettings { get; } = new(100, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(10));

    private async Task AddDeviceAsync(DeviceSerialNumber device, string panel, WorkForm input, WorkForm output, CancellationToken cancellationToken)
    {
        Assert.Equal(RegistrationResult.Saved, await Equipment.AddAsync(new DeviceRegistration(device, new PanelId(panel), new DeviceKind(device.Value[..2])), Panels, cancellationToken));
        Assert.Equal(WorkSettingChangeResult.Saved, await Settings.AddDeviceSettingAsync(new DeviceWorkSetting(device, input, output, 1), cancellationToken));
    }

    /// <summary>たまったイベントを届け、報告を送り終えるまで待つ（報告は、送るたびにイベントを足すことがあるので、落ち着くまで繰り返す）。</summary>
    public async Task SettleAsync(CancellationToken cancellationToken)
    {
        for (var i = 0; i < 5; i++)
        {
            await Bus.FlushAsync(cancellationToken);
            await Link.WhenReportsIdleAsync();
            await Link.WhenReviewIdleAsync();
        }
    }

    /// <summary>配車のイベントを、本物と同じ購読で届ける。</summary>
    public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        await Bus.PublishAsync(integrationEvent, cancellationToken);
        await SettleAsync(cancellationToken);
    }

    public EventMetadata Metadata(TransportId transport) => EventMetadata.CreateRoot($"transport:{transport}", Time);

    /// <summary>配車の「許可がほしい」を届け、相手が受け渡しを終えたことにする（ワークの受け渡しが、所在を変えて配車に伝える）。</summary>
    public async Task TransferAsync(TransportId transport, WorkId work, string endpoint, TransferSide side, CancellationToken cancellationToken)
    {
        var number = Ledger.Works().Single(w => w.Id == work).Number;
        await PublishAsync(new TransferPermissionRequested(Metadata(transport), transport, HostLinkTransports.WorkRequester, [number.CargoRef], endpoint, side), cancellationToken);
        Assert.Equal(WorkTransferReportResult.Recorded, await Transfers.ReportTransferCompletedAsync(transport, work, cancellationToken));
        await SettleAsync(cancellationToken);
    }

    /// <summary>上位に届いた報告の中身（届いた順）。</summary>
    public IReadOnlyList<HostReportContent> Delivered => [.. Sink.Received.Select(r => r.Content)];

    public void Dispose()
    {
        Link.Dispose();
        _book?.Dispose();
        foreach (var owned in _owned)
        {
            owned.Dispose();
        }
    }
}
