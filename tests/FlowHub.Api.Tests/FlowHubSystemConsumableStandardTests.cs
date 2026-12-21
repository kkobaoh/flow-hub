using System.Net;
using FlowHub.Api.Composition;
using FlowHub.Api.Composition.Screens;
using FlowHub.Api.Database;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Infrastructure;
using FlowHub.HostLink.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;
using FlowHub.Traffic.Contracts;
using FlowHub.WorkPlanning.Contracts;
using Microsoft.Extensions.Configuration;

namespace FlowHub.Api.Tests;

/// <summary>
/// 組み立てのテスト：消耗品の搬送のモードがスタンダード（docs/domain/host-link.md「消耗品のスタンダード」）。消耗品の搬送計画を組み込まず、入れ物の記録と、
/// 上位との連携（消耗品）を組み込む。ワークのモードとは独立に選べ、ワークの窓口と報告の帳面を分け合う（連番は1つにつながる）。
/// 現場：ステーション ST0001（パネル S。ダイシングブレードを扱う）、装置 AA0001（パネル D。プレートの置き場所 2）。プレートの種類 BLADE、プレートを運ぶキャリア X。
/// </summary>
public sealed class FlowHubSystemConsumableStandardTests : FlowHubSystemTestBase
{
    private static readonly StationSerialNumber St1 = new("ST0001");
    private static readonly DeviceSerialNumber Aa1 = new("AA0001");
    private static readonly ContainerId P1 = new("P-1");
    private static readonly PlateTypeId Blade = new("BLADE");
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly HostWorkPlace AtStation = HostWorkPlace.Of(ContainerPlace.Station(St1));

    private static HostContainerTransportRequest IntoDevice(HostCommandId command) =>
        new(command, P1, Blade, ContainerPlace.Device(Aa1)) { Source = HostContainerSource.At(ContainerPlace.Station(St1)) };

    private async Task SeedSiteAsync()
    {
        var options = Database;
        void Configure(Microsoft.EntityFrameworkCore.DbContextOptionsBuilder b, string schema) => Databases.Configure(b, options, schema);
        Task Initialize(Microsoft.EntityFrameworkCore.DbContext c, CancellationToken t) => Databases.InitializeAsync(c, options, t);

        var map = await MapDatabase.OpenAsync(b => Configure(b, MapDatabase.Schema), Initialize, Token);
        await map.PublishAsync(MapSnapshot.Create(
            [new Panel(A, PanelType.Normal, false), new Panel(S, PanelType.Transfer, false), new Panel(D, PanelType.Transfer, false)],
            [new Connection(A, S, 800, new Heading(0), false), new Connection(A, D, 800, new Heading(90), false)],
            drawing: new MapDrawing(1000, new Dictionary<PanelId, PanelPlacement>
            {
                [A] = new(new GridPosition(0, 1), CrossOffset.None, PanelOutline.None),
                [S] = new(new GridPosition(0, 0), CrossOffset.None, PanelOutline.None),
                [D] = new(new GridPosition(1, 1), CrossOffset.None, PanelOutline.None),
            })).Snapshot!, TestContext.Current.CancellationToken);
        var equipment = await EquipmentDatabase.OpenAsync(b => Configure(b, EquipmentDatabase.Schema), Initialize, Token);
        var consumables = await ConsumablesDatabase.OpenAsync(b => Configure(b, ConsumablesDatabase.Schema), Initialize, equipment, Token);
        await consumables.AddProcessTypeAsync(new ProcessTypeId("カット"), Token);
        await consumables.AddPlateTypeAsync(new PlateTypeSettings(Blade, 10), Token);
        await consumables.AddKindAsync(new ConsumableKindSettings(ConsumableKind.DicingBlade, new ProcessTypeId("カット"), new PlateCarriage(Blade)), Token);
        consumables.SavePlateCarrier(CarrierX);
        var panels = new HashSet<PanelId> { S, D };
        await equipment.AddAsync(new StationRegistration(St1, S), panels, Token);
        await consumables.AddStationAsync(new StationLayout(St1, S, [ConsumableKind.DicingBlade]), Token);
        await equipment.AddAsync(new DeviceRegistration(Aa1, D, new DeviceKind("AA")), panels, Token);
        await consumables.AddDeviceAsync(new DeviceLayout(Aa1, D, [], PlatePlaces: 2), Token);
    }

    private async Task<FlowHubSystem> StartAsync(string? workMode, string? consumableMode, Action<IEventSubscriptions>? subscribe = null)
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        configuration["HostLink:WorkMode"] = workMode;
        configuration["HostLink:ConsumableMode"] = consumableMode;
        configuration["Simulator:UseHost"] = "true"; // 上位の代わりに、仮の上位が報告を受ける（上位の URL とキーは要らない）
        _system = await FlowHubSystem.StartAsync(FlowHubSettings.Read(configuration, _directory), TimeProvider.System, _loggerFactory, subscribe ?? (_ => { }), Token);
        return _system;
    }

    private static ConsumableHostLinkPart.Linked LinkedOf(FlowHubSystem system) => Assert.IsType<ConsumableHostLinkPart.Linked>(system.ConsumableHostLink);

    /// <summary>仮の上位に届いた報告（届いた順）。裏で送るので、その件数が届くまで待つ。</summary>
    private static async Task<IReadOnlyList<HostReport>> DeliveredAsync(FlowHubSystem system, int count)
    {
        var sink = LinkedOf(system).SimulatedHost;
        Assert.True(await TestWait.EventuallyAsync(() => sink.Received.Count >= count), $"上位に届いた報告が {sink.Received.Count} 件です（{count} 件を待っていました）。");
        return sink.Received;
    }

    [Fact]
    public async Task 消耗品のスタンダードを選ぶと消耗品の搬送計画を組み込まずに入れ物の記録と上位との連携を組み込んで起動する()
    {
        await SeedSiteAsync();

        var system = await StartAsync(workMode: null, consumableMode: "Standard");

        Assert.IsType<ToolPlanningPart.LeftToHost>(system.ToolPlanning);
        Assert.IsType<WorkPlanningPart.BuiltIn>(system.WorkPlanning); // ワークは、インテグレーテッドのまま（2つの設定は独立）
        Assert.IsType<WorkHostLinkPart.NotLinked>(system.WorkHostLink);
        Assert.IsType<ConsumableHostLinkPart.Linked>(system.ConsumableHostLink);
        Assert.True(File.Exists(Path.Combine(_directory, "hostlink.db")));
        Assert.Equal(new HostLinkStatus("integrated", "standard", "connected") { ConsumableLinked = true, SendsReports = true }, system.ReadHostLink().ToStatus());
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains("HostLink:", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Standard")]
    public async Task 起動したときの停止を全体の状態として上位へ1回だけ報告する(string? workMode)
    {
        await SeedSiteAsync();

        var system = await StartAsync(workMode, consumableMode: "Standard");

        // 画面の操作を通らない停止（起動のときは、いつも停止から始める）も報告する。ワークの窓口もあれば、ワークの窓口だけが報告する（2回送らない）
        var first = (await DeliveredAsync(system, 1))[0];
        Assert.Equal((1L, (HostReportContent)StoppedOnLaunch), (first.Sequence, first.Content));
        await Task.Delay(200, Token);
        Assert.Single(LinkedOf(system).SimulatedHost.Received);
    }

    [Fact]
    public async Task インテグレーテッドなら入れ物の記録と上位との連携を組み込まない()
    {
        await SeedSiteAsync();

        var system = await StartAsync(workMode: null, consumableMode: null);

        Assert.IsType<ToolPlanningPart.BuiltIn>(system.ToolPlanning);
        Assert.IsType<ConsumableHostLinkPart.NotLinked>(system.ConsumableHostLink);
        Assert.Empty(system.ReadContainers());
        Assert.True(File.Exists(Path.Combine(_directory, "hostlink.db"))); // 上位との連携の DB は、モードの印のために、どのモードでも開く（2026-12-19。窓口は組み込まない）
    }

    [Fact]
    public async Task 上位の頼みで入れ物の搬送を配車へ頼み画面の搬送の一覧に入れ物を出し画面の取りやめを上位へ報告する()
    {
        await SeedSiteAsync();
        var system = await StartAsync(workMode: null, consumableMode: "Standard");
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var answer = await LinkedOf(system).Link.RequestTransportAsync(IntoDevice(C1), Token);
        await SettleAsync(system);

        Assert.Equal(new HostRequestAccepted(HostWaitingReason.OperationStopped), answer); // 起動したときは停止。受け付けて待たせる
        var transport = Assert.Single(system.Dispatching.ListTransports());
        Assert.Equal((HostLinkTransports.ConsumableRequester, "station:ST0001", "device:AA0001"), (transport.Requester, ((SourceTransferPoint)transport.Source).Endpoint, transport.DestinationEndpoint));
        var row = Assert.Single(system.ReadTransports());
        Assert.Equal(("container", new TransportContainerView("P-1", "BLADE"), true), (row.Purpose, row.Container, row.HostRequested));
        Assert.Equal([new ContainerSnapshot("P-1", "BLADE", new ContainerPlaceView("station", "ST0001", null, null))], system.ReadContainers());

        var canceled = await OperateAsync(client, $"/transports/{transport.Transport.Value}/cancel", "{}");

        Assert.Equal((HttpStatusCode.OK, "canceled"), canceled);
        Assert.Equal(
            [
                StoppedOnLaunch,
                new HostContainerLocationReport(P1, HostWorkPlace.Outside, AtStation),
                new HostContainerProgressReport(C1, P1, HostTransportProgress.Accepted),
                new HostContainerProgressReport(C1, P1, HostTransportProgress.Waiting, HostWaitingReason.OperationStopped),
                new HostContainerProgressReport(C1, P1, HostTransportProgress.Canceled),
            ],
            (await DeliveredAsync(system, 5)).Select(r => r.Content));
    }

    [Fact]
    public async Task 画面から入れ物を取り除けて所在の変化を上位へ報告し消耗品の上位の役割の構成の操作は断る()
    {
        await SeedSiteAsync();
        var system = await StartAsync(workMode: null, consumableMode: "Standard");
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        Assert.IsType<HostRequestAccepted>(await LinkedOf(system).Link.RequestTransportAsync(IntoDevice(C1), Token));
        await SettleAsync(system);

        var notLost = await OperateAsync(client, "/consumables/containers/P-1/location", """{ "kind": "device", "serialNumber": "AA0001" }""");
        var removed = await OperateAsync(client, "/consumables/containers/P-1/remove", "{}");
        var unknown = await OperateAsync(client, "/consumables/containers/P-9/remove", "{}");
        var variety = await OperateAsync(client, "/configuration/varieties", """{ "id": "DB-1", "kind": "dicingBlade" }""");
        var stocker = await OperateAsync(client, "/devices/AA0001/stocker-setting", """{ "counts": {} }""");

        Assert.Equal((HttpStatusCode.OK, "notCorrectable"), notLost);
        Assert.Equal((HttpStatusCode.OK, "saved"), removed);
        Assert.Equal((HttpStatusCode.OK, "notFound"), unknown);
        Assert.Equal("hostRole", variety.Result); // 品種は、上位が持つ
        Assert.Equal(HttpStatusCode.NotFound, stocker.Status); // ストッカーの設定の窓口は、開かない
        Assert.Empty(system.ReadContainers());
        Assert.Contains(new HostContainerLocationReport(P1, AtStation, HostWorkPlace.Outside), (await DeliveredAsync(system, 5)).Select(r => r.Content));
    }

    [Fact]
    public async Task ワークもスタンダードなら報告の帳面を分け合い連番は1つにつながりAGVの警報と運転の状態は1回だけ報告する()
    {
        await SeedSiteAsync();
        var system = await StartAsync(workMode: "Standard", consumableMode: "Standard");
        var works = Assert.IsType<WorkHostLinkPart.Linked>(system.WorkHostLink);
        Assert.Same(works.SimulatedHost, LinkedOf(system).SimulatedHost); // 仮の上位は1つ

        Assert.IsType<HostRequestAccepted>(await LinkedOf(system).Link.RequestTransportAsync(IntoDevice(C1), Token));
        await system.Events.PublishAsync(new AgvFaulted(EventMetadata.CreateRoot("test", TimeProvider.System), new AgvSerialNumber("AG0001")), Token);
        await SettleAsync(system);

        var reports = await DeliveredAsync(system, 5); // 起動したときの停止と、頼みの3つと、警報
        Assert.Equal(Enumerable.Range(1, reports.Count).Select(i => (long)i), reports.Select(r => r.Sequence));
        Assert.Single(reports, r => r.Content is HostAlarmReport { Alarm: HostAlarm.AgvError });
        Assert.Equal(StoppedOnLaunch, Assert.Single(reports, r => r.Content is HostOperationReport).Content); // 運転の状態も1回だけ
        Assert.Equal(new HostLinkStatus("standard", "standard", "connected") { WorkLinked = true, ConsumableLinked = true, SendsReports = true }, system.ReadHostLink().ToStatus());
    }

    [Fact]
    public async Task 入れ物の照合の食い違いと所在不明と許可の断りと送れなかったことを画面のメッセージで知らせる()
    {
        await SeedSiteAsync();
        var system = await StartAsync(workMode: null, consumableMode: "Standard");
        var transport = new TransportId(3);
        var metadata = EventMetadata.CreateRoot("test", TimeProvider.System);

        await system.Events.PublishAsync(new ContainerTransferMismatched(metadata, transport, P1, new ContainerId("P-9")), Token);
        await system.Events.PublishAsync(new ContainerLocationChanged(EventMetadata.CreateRoot("test", TimeProvider.System), P1, new ContainerAt(ContainerPlace.Station(St1)), new ContainerLost(ContainerLostReason.IdMismatch)), Token);
        await system.Events.PublishAsync(new ContainerTransferNotGranted(EventMetadata.CreateRoot("test", TimeProvider.System), transport, "P-1", "device:AA0001", ContainerTransferRefusal.ContainerNotThere), Token);
        await system.Events.PublishAsync(new ContainerTransferGrantFailed(EventMetadata.CreateRoot("test", TimeProvider.System), transport, P1, "ST0001", "つながらない"), Token);
        await SettleAsync(system); // 上位への報告などの裏の処理が届けている途中でも、届け終えてから読む

        var titles = system.Notices.Recent.Select(n => n.Title).ToArray();
        Assert.Contains("受け渡した入れ物の ID が約束と違います", titles);
        Assert.Contains("入れ物の所在がわからなくなりました", titles);
        Assert.Contains("入れ物の受け渡しの許可を出しませんでした", titles);
        Assert.Contains("入れ物の受け渡しの許可を送れませんでした", titles);
    }

    /// <summary>裏の処理の代わり：届け始めたことを知らせ、続けてよいと言われるまで待つ購読者。</summary>
    private sealed record BackgroundHappened(EventMetadata Metadata) : IIntegrationEvent;

    private sealed class BlockingBackground(TaskCompletionSource started, Task release) : IEventSubscriber<BackgroundHappened>
    {
        public async Task HandleAsync(BackgroundHappened integrationEvent, CancellationToken cancellationToken)
        {
            started.TrySetResult();
            await release;
        }
    }

    [Fact]
    public async Task 裏の処理が届けている途中の後始末はすぐ戻り知らせは裏の処理が届け終えてから出る()
    {
        // 上のテストがたまに落ちたわけ（2026-12-20 に調べた）：上位への報告やタイマーなどの裏の処理が届けている途中だと、後始末はすぐ戻るので、
        // 戻った直後に読むと、まだ知らせが出ていない。届け終えるまで待てば（SettleAsync）出る
        await SeedSiteAsync();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var system = await StartAsync(workMode: null, consumableMode: "Standard", s => s.Subscribe(() => new BlockingBackground(started, release.Task))); // 登録は起動のときだけ
        await system.Events.PublishAsync(new BackgroundHappened(EventMetadata.CreateRoot("background", TimeProvider.System)), Token);
        var background = Task.Run(() => system.AfterWorkAsync(Token), Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

        await system.Events.PublishAsync(new ContainerTransferMismatched(EventMetadata.CreateRoot("test", TimeProvider.System), new TransportId(3), P1, new ContainerId("P-9")), Token);
        await system.AfterWorkAsync(Token);

        Assert.DoesNotContain(system.Notices.Recent, n => n.Title == "受け渡した入れ物の ID が約束と違います"); // まだ届いていない
        release.SetResult();
        await SettleAsync(system);
        Assert.Contains(system.Notices.Recent, n => n.Title == "受け渡した入れ物の ID が約束と違います");
        await background;
    }

    [Fact]
    public async Task ワークがインテグレーテッドで消耗品がスタンダードなら消耗品の窓口はワークの搬送を扱わない()
    {
        await SeedSiteAsync();
        var system = await StartAsync(workMode: null, consumableMode: "Standard");
        var transport = new TransportId(99);

        // ワークの搬送計画が頼んだ搬送の知らせ（このシステムが決めるワークの搬送）
        await system.Events.PublishAsync(new TransportCompleted(EventMetadata.CreateRoot("test", TimeProvider.System), transport, WorkTransports.Requester), Token);
        await system.Events.PublishAsync(new TransportInterrupted(EventMetadata.CreateRoot("test", TimeProvider.System), transport, HostLinkTransports.WorkRequester), Token);
        await SettleAsync(system);
        await LinkedOf(system).WhenReportsIdleAsync();

        Assert.DoesNotContain(LinkedOf(system).SimulatedHost.Received, r => r.Content is HostTransportProgressReport or HostContainerProgressReport);
        Assert.Empty(LinkedOf(system).Link.Transports());
    }

    [Fact]
    public async Task ワークがスタンダードで消耗品がインテグレーテッドならワークの窓口は消耗品の搬送を扱わない()
    {
        await SeedSiteAsync();
        var system = await StartAsync(workMode: "Standard", consumableMode: null);
        var works = Assert.IsType<WorkHostLinkPart.Linked>(system.WorkHostLink);
        var transport = new TransportId(99);

        // 消耗品の搬送計画が頼んだ搬送の知らせ（このシステムが決める消耗品の搬送）
        await system.Events.PublishAsync(new TransportCompleted(EventMetadata.CreateRoot("test", TimeProvider.System), transport, ConsumablesTransports.Requester), Token);
        await system.Events.PublishAsync(new TransportCompleted(EventMetadata.CreateRoot("test", TimeProvider.System), transport, HostLinkTransports.ConsumableRequester), Token);
        await SettleAsync(system);
        await works.WhenReportsIdleAsync();

        Assert.IsType<ToolPlanningPart.BuiltIn>(system.ToolPlanning);
        Assert.IsType<ConsumableHostLinkPart.NotLinked>(system.ConsumableHostLink);
        Assert.DoesNotContain(works.SimulatedHost.Received, r => r.Content is HostTransportProgressReport or HostContainerProgressReport);
    }
}
