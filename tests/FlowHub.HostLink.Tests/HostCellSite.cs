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
/// セルとしての窓口（上位とつなぐインテグレーテッド）のテストの「現場」：本物のワークの管理（DB に残さない）、配車の代わり、運転状態の代わり、上位の代わり。
/// ローダー LD0001（受け渡しパネル L1。そのままで入庫、フレームで出庫）、装置 FR0001（P1。そのまま → フレーム）と DC0001（P2。フレーム → フレーム）。
/// レシピ R1（FR0001 → DC0001）と R2（DC0001 だけ：そのままのワークには、形が合わない）、サイズ 12インチ。入庫の指定をするもとは「上位」。
/// </summary>
internal sealed class HostCellSite : IDisposable
{
    public static readonly DateTimeOffset Start = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
    public static readonly LoaderSerialNumber Ld1 = new("LD0001");
    public static readonly DeviceSerialNumber Fr1 = new("FR0001");
    public static readonly DeviceSerialNumber Dc1 = new("DC0001");
    public static readonly RecipeId R1 = new("R1");
    public static readonly RecipeId R2 = new("R2");
    public static readonly WorkSizeId Size12 = new("12インチ");
    private static readonly HashSet<PanelId> Panels = [new("P1"), new("P2"), new("L1")];

    private readonly InProcessEvents _events = new();

    private IEventSubscriptions _subscriptions => _events.Subscriptions;
    private readonly List<IDisposable> _owned = [];

    private HostCellSite(FakeTimeProvider time, HostCellSite? previous)
    {
        Time = time;
        Sink = previous?.Sink ?? new RecordingSink();
        Designations = previous?.Designations ?? new MemoryDesignationRepository();
        Reports = previous?.Reports ?? new MemoryReportRepository();
        Bus = new RecordingBus(_events);
        Equipment = InMemoryEquipment.Create();
        Settings = InMemoryWorks.Create(Equipment);
        Ledger = InMemoryWorks.CreateLedger(Settings, Bus, time);
        Transfers = WorkTransfers.Create(Ledger, Partners, Partners, Dispatching, Bus, time);
        WorksSubscriptions.Register(_subscriptions, Transfers);
        _owned.Add(Transfers);
    }

    public FakeTimeProvider Time { get; }

    public RecordingBus Bus { get; }

    public IEquipmentRegistry Equipment { get; }

    public IWorkSettings Settings { get; }

    public IWorkLedger Ledger { get; }

    public WorkTransferService Transfers { get; }

    public FakeDispatching Dispatching { get; } = new();

    public FakeAgvDirectory Agvs { get; } = new();

    public AcceptingPartners Partners { get; } = new();

    /// <summary>運転状態の代わり（起動のときは、停止）。</summary>
    public FakeOperationSwitch Operation { get; } = new();

    public RecordingSink Sink { get; }

    public MemoryDesignationRepository Designations { get; }

    public MemoryReportRepository Reports { get; }

    private HostReportBook? _book;

    /// <summary>まだ上位へ届いていない報告（連番の順）。</summary>
    public IReadOnlyList<HostReport> PendingReports => _book!.Pending;

    /// <summary>セルとしての窓口。</summary>
    public HostCellLinkService Link { get; private set; } = null!;

    public static Task<HostCellSite> CreateAsync(CancellationToken cancellationToken, DesignationSource source = DesignationSource.Upstream) =>
        CreateAsync(previous: null, source, cancellationToken);

    /// <summary>再起動したあとの現場：受けた指定と報告の保存先、上位の代わりは前のものを使い、ほか（ワークの記録、窓口）は作り直す。</summary>
    public static Task<HostCellSite> RestartAsync(HostCellSite previous, CancellationToken cancellationToken) =>
        CreateAsync(previous, DesignationSource.Upstream, cancellationToken);

    private static async Task<HostCellSite> CreateAsync(HostCellSite? previous, DesignationSource source, CancellationToken cancellationToken)
    {
        var site = new HostCellSite(new FakeTimeProvider(previous?.Time.GetUtcNow() ?? Start), previous);
        await site.AddDeviceAsync(Fr1, "P1", WorkForm.Bare, WorkForm.Framed, cancellationToken);
        await site.AddDeviceAsync(Dc1, "P2", WorkForm.Framed, WorkForm.Framed, cancellationToken);
        Assert.Equal(
            WorkSettingChangeResult.Saved,
            await site.Settings.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1"), new LoaderKind("LD")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), Panels, cancellationToken));
        Assert.Equal(WorkSettingChangeResult.Saved, await site.Settings.AddSizeAsync(Size12, cancellationToken));
        Assert.Empty((await site.Settings.AddRecipeAsync(new Recipe(R1, [StepAt(Fr1), StepAt(Dc1)]), cancellationToken)).Problems);
        Assert.Empty((await site.Settings.AddRecipeAsync(new Recipe(R2, [StepAt(Dc1)]), cancellationToken)).Problems);
        await site.Settings.SetDesignationSourceAsync(source, cancellationToken);

        site._book = new HostReportBook(site.Reports, site.Sink, site.Bus, site.Time, new HostReportSettings(100, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(10)));
        site.Link = new HostCellLinkService(site.Designations, site._book, site.Ledger, site.Ledger, site.Settings, site.Operation, site.Agvs, site.Bus, site.Time);
        HostCellSubscriptions.Register(site._subscriptions, site.Link);
        await site._book.LoadAsync(cancellationToken); // 本物の組み立てと同じく、帳面は窓口より先に読み、窓口のあとで閉じる
        await site.Link.LoadAsync(cancellationToken);

        // 本物の配車と同じく、スタートに変わったら、スタートを知らせる（届くのは、たまったイベントを届けるとき）
        site.Operation.Started = () => site.Bus.PublishAsync(new OperationStarted(EventMetadata.CreateRoot("operation", site.Time)), CancellationToken.None);
        return site;
    }

    /// <summary>人が、画面でスタートした（配車がスタートに変わり、スタートの知らせが届く）。</summary>
    public async Task StartOnScreenAsync(CancellationToken cancellationToken)
    {
        Assert.Equal(HostStartResult.Accepted, await Operation.StartAsync(cancellationToken));
        await SettleAsync(cancellationToken);
    }

    private static RecipeStep StepAt(DeviceSerialNumber device) => new([new RecipeStepDevice(device, new DeviceDataName($"data-{device.Value}"))]);

    private async Task AddDeviceAsync(DeviceSerialNumber device, string panel, WorkForm input, WorkForm output, CancellationToken cancellationToken)
    {
        Assert.Equal(RegistrationResult.Saved, await Equipment.AddAsync(new DeviceRegistration(device, new PanelId(panel), new DeviceKind(device.Value[..2])), Panels, cancellationToken));
        Assert.Equal(WorkSettingChangeResult.Saved, await Settings.AddDeviceSettingAsync(new DeviceWorkSetting(device, input, output, 1), cancellationToken));
    }

    /// <summary>たまったイベントを届け、報告を送り終えるまで待つ。</summary>
    public async Task SettleAsync(CancellationToken cancellationToken)
    {
        for (var i = 0; i < 5; i++)
        {
            await Bus.FlushAsync(cancellationToken);
            await Link.WhenReportsIdleAsync();
        }
    }

    public async Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent
    {
        await Bus.PublishAsync(integrationEvent, cancellationToken);
        await SettleAsync(cancellationToken);
    }

    public EventMetadata Metadata(TransportId transport) => EventMetadata.CreateRoot($"transport:{transport}", Time);

    /// <summary>ローダーの「入庫した」を、ワークの記録に渡し、そのあとで窓口に伝える（組み立てと同じ流れ）。</summary>
    public async Task<WorkEntryResult> EnterAsync(WorkId work, CancellationToken cancellationToken)
    {
        var entered = await Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Of(work), cancellationToken);
        await Link.OnWorkEnteredAsync(Ld1, entered, cancellationToken);
        await SettleAsync(cancellationToken);
        return entered;
    }

    /// <summary>配車の「許可がほしい」を届け、相手が受け渡しを終えたことにする（ワークの受け渡しが、所在を変える）。ワークの搬送計画が頼んだ搬送。</summary>
    public async Task TransferAsync(TransportId transport, WorkId work, string endpoint, TransferSide side, CancellationToken cancellationToken)
    {
        var number = Ledger.Works().Single(w => w.Id == work).Number;
        await PublishAsync(new TransferPermissionRequested(Metadata(transport), transport, WorkTransportRequests.Requester, [number.CargoRef], endpoint, side), cancellationToken);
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

        (Ledger as IDisposable)?.Dispose();
    }
}

/// <summary>運転状態を切り替えるポートの代わり（起動のときは、停止）。</summary>
internal sealed class FakeOperationSwitch : IHostOperationSwitch
{
    public bool IsRunning { get; set; }

    /// <summary>次のスタートの結果（マップが公開されていない、など）。</summary>
    public HostStartResult NextStart { get; set; } = HostStartResult.Accepted;

    public int Starts { get; private set; }

    public int Stops { get; private set; }

    /// <summary>停止からスタートに変わったときに呼ぶ（本物の配車は、スタートを知らせる）。</summary>
    public Func<Task> Started { get; set; } = () => Task.CompletedTask;

    public async Task<HostStartResult> StartAsync(CancellationToken cancellationToken)
    {
        Starts++;
        if (NextStart == HostStartResult.Accepted && !IsRunning)
        {
            IsRunning = true;
            await Started();
        }

        return NextStart;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Stops++;
        IsRunning = false;
        return Task.CompletedTask;
    }
}

/// <summary>受けた指定の保存先の代わり（再起動しても残る）。</summary>
internal sealed class MemoryDesignationRepository : IHostDesignationRepository
{
    public Dictionary<HostCommandId, HostDesignation> Saved { get; } = [];

    public Task<IReadOnlyList<HostDesignation>> LoadAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<HostDesignation>>([.. Saved.Values]);

    public Task SaveAsync(HostDesignation designation, CancellationToken cancellationToken)
    {
        Saved[designation.Request.Command] = designation;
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
