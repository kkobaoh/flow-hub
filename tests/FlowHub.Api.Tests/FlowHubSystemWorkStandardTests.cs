using System.Net;
using FlowHub.Api.Composition;
using FlowHub.Api.Composition.Screens;
using FlowHub.Api.Database;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Infrastructure;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Infrastructure;
using FlowHub.Gateway.Agv;
using FlowHub.HostLink.Contracts;
using FlowHub.Identity.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;
using FlowHub.Notifications.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Simulator;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Infrastructure;
using FlowHub.Works.Contracts;
using FlowHub.Works.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>
/// 組み立てのテスト：ワークの搬送のモードがスタンダード（docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」）。
/// ワークの搬送計画を組み込まず、上位との連携を組み込む。上位の役割の画面の操作は断り、現場の操作は残す。
/// 現場：ローダー LD0001（パネル L。そのままで入庫、フレームで出庫）、装置 AA0001（パネル D。そのまま → フレーム）。
/// </summary>
public sealed class FlowHubSystemWorkStandardTests : FlowHubSystemTestBase
{
    private static readonly PanelId L = new("L");
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Aa1 = new("AA0001");
    private static readonly WorkId W1 = new("W-1");
    private static readonly HostCommandId C1 = new("C-1");

    private static HostWorkTransportRequest FromLoader(HostCommandId command) =>
        new(command, W1, WorkAcceptor.Device(Aa1)) { Source = HostRequestedSource.At(WorkAcceptor.Loader(Ld1)) };

    /// <summary>マップ（A に、L と D の受け渡しパネルがつながる）、装置とローダーとそのワークの設定、キャリアの種類を DB に入れる。</summary>
    private async Task SeedSiteAsync()
    {
        var options = Database;
        void Configure(Microsoft.EntityFrameworkCore.DbContextOptionsBuilder b, string schema) => Databases.Configure(b, options, schema);
        Task Initialize(Microsoft.EntityFrameworkCore.DbContext c, CancellationToken t) => Databases.InitializeAsync(c, options, t);

        var map = await MapDatabase.OpenAsync(b => Configure(b, MapDatabase.Schema), Initialize, Token);
        map.Publish(MapSnapshot.Create(
            [new Panel(A, PanelType.Normal, false), new Panel(L, PanelType.Transfer, false), new Panel(D, PanelType.Transfer, false)],
            [new Connection(A, L, 800, new Heading(0), false), new Connection(A, D, 800, new Heading(90), false)],
            drawing: new MapDrawing(1000, new Dictionary<PanelId, PanelPlacement>
            {
                [A] = new(new GridPosition(0, 1), CrossOffset.None, PanelOutline.None),
                [L] = new(new GridPosition(0, 0), CrossOffset.None, PanelOutline.None),
                [D] = new(new GridPosition(1, 1), CrossOffset.None, PanelOutline.None),
            })).Snapshot!);
        var traffic = await TrafficDatabase.OpenAsync(b => Configure(b, TrafficDatabase.Schema), Initialize, Token);
        await traffic.AddAgvTypeAsync("small", new AgvMotion(500, 250, 90), Token);
        var dispatching = await DispatchingDatabase.OpenAsync(b => Configure(b, DispatchingDatabase.Schema), Initialize, Token);
        await dispatching.AddAgvTypeAsync("small", goChargeBelowPercent: ChargePercent.Default, resumeAtPercent: ChargePercent.Default, Token);

        var panels = new HashSet<PanelId> { L, D };
        var equipment = await EquipmentDatabase.OpenAsync(b => Configure(b, EquipmentDatabase.Schema), Initialize, Token);
        var consumables = await ConsumablesDatabase.OpenAsync(b => Configure(b, ConsumablesDatabase.Schema), Initialize, equipment, Token);
        await equipment.AddAsync(new DeviceRegistration(Aa1, D, new DeviceKind("AA")), panels, Token);
        await consumables.AddDeviceAsync(new FlowHub.Consumables.Contracts.DeviceLayout(Aa1, D, []), Token);
        var works = await WorksDatabase.OpenAsync(b => Configure(b, WorksDatabase.Schema), Initialize, equipment, new IgnoringPublisher(), new FakeTimeProvider(), Token);
        Assert.Equal(WorkSettingChangeResult.Saved, await works.AddDeviceSettingAsync(new DeviceWorkSetting(Aa1, WorkForm.Bare, WorkForm.Framed, 1), Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await works.AddLoaderAsync(new LoaderRegistration(Ld1, L), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), panels, Token));
        await works.SetCarrierAsync(WorkForm.Bare, CarrierX, Token);
        await works.SetCarrierAsync(WorkForm.Framed, CarrierX, Token);
    }

    private sealed class IgnoringPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    private async Task<FlowHubSystem> StartAsync(string? workMode, Action<ConfigurationManager>? configure = null)
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        configuration["HostLink:WorkMode"] = workMode;
        configuration["Simulator:DeviceTransferDelay"] = "00:00:00.050";
        configuration["Simulator:UseHost"] = "true"; // 上位の代わりに、仮の上位が報告を受ける（上位の URL とキーは要らない）
        configure?.Invoke(configuration);
        _system = await FlowHubSystem.StartAsync(FlowHubSettings.Read(configuration, _directory), TimeProvider.System, _loggerFactory, Token);
        return _system;
    }

    private static IHostWorkLink LinkOf(FlowHubSystem system) => Assert.IsType<WorkHostLinkPart.Linked>(system.WorkHostLink).Link;

    /// <summary>仮の上位に届いた報告の中身（届いた順）。裏で送るので、その件数が届くまで待つ。</summary>
    private static async Task<IReadOnlyList<HostReportContent>> DeliveredAsync(FlowHubSystem system, int count)
    {
        var sink = Assert.IsType<WorkHostLinkPart.Linked>(system.WorkHostLink).SimulatedHost;
        Assert.True(await TestWait.EventuallyAsync(() => sink.Received.Count >= count), $"上位に届いた報告が {sink.Received.Count} 件です（{count} 件を待っていました）。");
        return [.. sink.Received.Select(r => r.Content)];
    }

    [Fact]
    public async Task ワークのスタンダードを選ぶと搬送計画を組み込まずに上位との連携を組み込んで起動する()
    {
        await SeedSiteAsync();

        var system = await StartAsync("Standard");

        Assert.IsType<WorkPlanningPart.LeftToHost>(system.WorkPlanning);
        Assert.IsType<ToolPlanningPart.BuiltIn>(system.ToolPlanning); // 消耗品は、インテグレーテッドのまま（2つの設定は独立）
        Assert.IsType<WorkHostLinkPart.Linked>(system.WorkHostLink);
        Assert.True(File.Exists(Path.Combine(_directory, "hostlink.db")));
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains("HostLink:", StringComparison.Ordinal));
        Assert.Empty(system.WorkLedger.Acceptances()); // 装置とローダーの「受け入れできる」の知らせは、受けない（上位が受ける）
    }

    [Fact]
    public async Task 起動したときの停止を全体の状態として最初に上位へ報告する()
    {
        await SeedSiteAsync();

        var system = await StartAsync("Standard");

        // 画面の操作を通らない停止（起動のときは、いつも停止から始める）も報告する
        Assert.Equal([new HostOperationReport(HostOperationState.Stopped)], await DeliveredAsync(system, 1));
    }

    [Fact]
    public async Task 起動したらすぐスタートにする設定なら停止とスタートを起きた順に報告する()
    {
        await SeedSiteAsync();

        var system = await StartAsync("Standard", c => c["System:StartOnLaunch"] = "true");

        Assert.True(system.Dispatching.IsRunning);
        Assert.Equal(
            [new HostOperationReport(HostOperationState.Stopped), new HostOperationReport(HostOperationState.Started)],
            await DeliveredAsync(system, 2));
    }

    [Fact]
    public async Task インテグレーテッドなら上位との連携を組み込まない()
    {
        await SeedSiteAsync();

        var system = await StartAsync(workMode: null);

        Assert.IsType<WorkPlanningPart.BuiltIn>(system.WorkPlanning);
        Assert.IsType<WorkHostLinkPart.NotLinked>(system.WorkHostLink);
        Assert.True(File.Exists(Path.Combine(_directory, "hostlink.db"))); // 上位との連携の DB は、モードの印のために、どのモードでも開く（2026-12-19。窓口は組み込まない）
        Assert.Equal(2, system.WorkLedger.Acceptances().Count); // 装置とローダーの「受け入れできる」の知らせは、今までどおり受ける
    }

    [Fact]
    public async Task 上位の頼みを受けて配車へ頼み画面の搬送の取りやめと運転の停止も上位へ報告する()
    {
        await SeedSiteAsync();
        var system = await StartAsync("Standard");
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var answer = await LinkOf(system).RequestTransportAsync(FromLoader(C1), Token);
        await system.AfterWorkAsync(Token);

        Assert.Equal(new HostRequestAccepted(HostWaitingReason.OperationStopped), answer); // 起動したときは停止。受け付けて待たせる
        var transport = Assert.Single(system.Dispatching.ListTransports());
        Assert.Equal((HostLinkTransports.WorkRequester, "loader:LD0001", "device:AA0001"), (transport.Requester, ((SourceTransferPoint)transport.Source).Endpoint, transport.DestinationEndpoint));
        Assert.Equal(new OnLoader(Ld1), Assert.Single(system.WorkLedger.Works()).Location);
        Assert.Equal(new Dictionary<TransportId, WorkNumber> { [transport.Transport] = system.WorkLedger.Works()[0].Number }, system.WorkHostLink.ActiveTrips());

        // 現場の操作は残す：運転のスタートと停止、搬送の取りやめ
        using var started = await client.PostAsync(new Uri("/system/start", UriKind.Relative), null, Token);
        await system.AfterWorkAsync(Token); // 画面の操作は、続きの処理（配車のスタートの知らせを届ける）を待たずに返るので、届け終えるのを待つ
        using var stopped = await client.PostAsync(new Uri("/system/stop", UriKind.Relative), null, Token);
        using var stoppedAgain = await client.PostAsync(new Uri("/system/stop", UriKind.Relative), null, Token);
        var canceled = await OperateAsync(client, $"/transports/{transport.Transport.Value}/cancel", "{}");

        Assert.Equal(HttpStatusCode.NoContent, started.StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        Assert.Equal((HttpStatusCode.OK, "canceled"), canceled);
        Assert.Equal(
            [
                StoppedOnLaunch,
                new HostWorkLocationReport(W1, HostWorkPlace.Outside, HostWorkPlace.Of(WorkAcceptor.Loader(Ld1))),
                new HostTransportProgressReport(C1, HostTransportProgress.Accepted),
                new HostTransportProgressReport(C1, HostTransportProgress.Waiting, HostWaitingReason.OperationStopped),
                // 配車は、スタートにすると、割り当てを試みてから、スタートを知らせる（AGV を登録していない現場なので、運べる AGV がいない）
                new HostTransportProgressReport(C1, HostTransportProgress.Waiting, HostWaitingReason.NoAgvForCarrier),
                new HostOperationReport(HostOperationState.Started),
                new HostOperationReport(HostOperationState.Stopped), // 2回目の停止は、もう停止なので報告しない
                new HostTransportProgressReport(C1, HostTransportProgress.Canceled),
            ],
            await DeliveredAsync(system, 8));
        Assert.Empty(LinkOf(system).Transports());
    }

    [Fact]
    public async Task スタンダードでは上位の役割の操作を断り現場の操作は受ける()
    {
        await SeedSiteAsync();
        var system = await StartAsync("Standard");
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        Assert.IsType<HostRequestAccepted>(await LinkOf(system).RequestTransportAsync(FromLoader(C1), Token));
        await system.AfterWorkAsync(Token);

        var designate = await OperateAsync(client, "/works/W-1/designate", """{ "recipe": "R1", "size": "12インチ" }""");
        var priority = await OperateAsync(client, "/works/W-1/priority", """{ "priority": 1 }""");
        var retry = await OperateAsync(client, "/works/W-1/retry-processing", "{}");
        var addRecipe = await OperateAsync(client, "/configuration/recipes", """{ "id": "R1", "steps": [[{ "serialNumber": "AA0001", "deviceData": "d" }]] }""");
        var editRecipe = await OperateAsync(client, "/configuration/recipes/R1/edit", """{ "steps": [[{ "serialNumber": "AA0001", "deviceData": "d" }]] }""");
        var deleteRecipe = await OperateAsync(client, "/configuration/recipes/R1/delete", "{}");
        var source = await OperateAsync(client, "/configuration/work-designation-source", """{ "source": "upstream" }""");
        var size = await OperateAsync(client, "/configuration/work-sizes", """{ "id": "12インチ" }""");
        var removed = await OperateAsync(client, "/works/W-1/remove", "{}");

        Assert.All([designate, priority, retry, addRecipe, editRecipe, deleteRecipe, source], refused => Assert.Equal((HttpStatusCode.OK, "hostRole"), refused));
        Assert.Empty(system.WorkSettings.Recipes());
        Assert.Equal(DesignationSource.Screen, system.WorkSettings.DesignationSource());
        Assert.Equal((HttpStatusCode.OK, "saved"), size); // このシステムが持つ設定は、変えられる
        Assert.Equal((HttpStatusCode.OK, "saved"), removed); // 現場の操作（取り除いた）は残す
        Assert.Empty(system.WorkLedger.Works());
        var delivered = await DeliveredAsync(system, 6);
        Assert.Equal(
            [new HostWorkLocationReport(W1, HostWorkPlace.Of(WorkAcceptor.Loader(Ld1)), HostWorkPlace.Outside), new HostTransportProgressReport(C1, HostTransportProgress.Canceled)],
            delivered.Skip(4)); // 起動したときの停止と、頼みを受けたときの3つのあと
    }

    [Fact]
    public async Task インテグレーテッドなら上位の役割の操作も今までどおり受ける()
    {
        await SeedSiteAsync();
        var system = await StartAsync(workMode: null);
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        var addRecipe = await OperateAsync(client, "/configuration/recipes", """{ "id": "R1", "steps": [[{ "serialNumber": "AA0001", "deviceData": "d" }]] }""");
        var designate = await OperateAsync(client, "/works/W-9/designate", """{ "recipe": "R1", "size": "12インチ" }""");

        Assert.Equal((HttpStatusCode.OK, "saved"), addRecipe);
        Assert.Equal((HttpStatusCode.OK, "notFound"), designate);
    }

    [Fact]
    public async Task インテグレーテッドのとき割り当て前のワークの搬送を画面で取りやめたら搬送計画は頼んだ搬送の記録を消して予約を解く()
    {
        await SeedSiteAsync();
        var system = await StartAsync(workMode: null);
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await OperateAsync(client, "/configuration/recipes", """{ "id": "R1", "steps": [[{ "serialNumber": "AA0001", "deviceData": "d" }]] }""");
        await OperateAsync(client, "/configuration/work-sizes", """{ "id": "12インチ" }""");
        await system.WorkLedger.ReportEnteredAsync(Ld1, ReadWorkId.Of(W1), Token);
        Assert.Equal((HttpStatusCode.OK, "designated"), await OperateAsync(client, "/works/W-1/designate", """{ "recipe": "R1", "size": "12インチ" }"""));

        // スタートにすると、搬送計画が選んで頼む（仮の装置は、起動のときに「受け入れできる」と知らせてある）。画面の操作は、続きの処理を待たずに返るので、待つ
        using var started = await client.PostAsync(new Uri("/system/start", UriKind.Relative), null, Token);
        Assert.True(await TestWait.EventuallyAsync(() => system.WorkPlanning.ActiveTrips().Count == 1), "搬送計画が、ワークの搬送を頼んでいません。");

        // AGV がいないので、頼んだ搬送は割り当て待ちのまま。搬送計画は、頼んだ搬送を覚え、装置の知らせを予約している
        var transport = Assert.Single(system.Dispatching.ListTransports());
        Assert.IsType<WaitingForAgv>(transport.Progress);
        Assert.Equal([transport.Transport], system.WorkPlanning.ActiveTrips().Keys);
        Assert.Single(system.WorkLedger.Reservations());

        var canceled = await OperateAsync(client, $"/transports/{transport.Transport.Value}/cancel", "{}");

        // 取りやめた搬送の記録を持ち続けない。予約を解くので、割り当てたあとの取りやめと同じく、選び直して頼み直す（覚えている搬送は、配車にある搬送だけ）
        Assert.Equal((HttpStatusCode.OK, "canceled"), canceled);
        Assert.True(
            await TestWait.EventuallyAsync(() => !system.WorkPlanning.ActiveTrips().ContainsKey(transport.Transport) && system.WorkPlanning.ActiveTrips().Count == 1),
            $"搬送計画が、取りやめた搬送 #{transport.Transport} の記録を持ち続けています（覚えている搬送：{string.Join("、", system.WorkPlanning.ActiveTrips().Keys)}）。");
        Assert.Equal(system.Dispatching.ListTransports().Select(t => t.Transport), system.WorkPlanning.ActiveTrips().Keys);
        Assert.Single(system.WorkLedger.Reservations());
    }

    [Fact]
    public async Task スタンダードの受け渡しはワークの管理が行い装置で降ろしても加工のリクエストを出さず装置の知らせも受けない()
    {
        await SeedSiteAsync();
        var system = await StartAsync("Standard");
        Assert.IsType<HostRequestAccepted>(await LinkOf(system).RequestTransportAsync(FromLoader(C1), Token));
        var transport = Assert.Single(system.Dispatching.ListTransports()).Transport;
        var number = Assert.Single(system.WorkLedger.Works()).Number;
        TransferPermissionRequested Permission(string endpoint, TransferSide side) =>
            new(EventMetadata.Start($"transport:{transport}", TimeProvider.System), transport, HostLinkTransports.WorkRequester, [number.CargoRef], endpoint, side);

        // 配車の「許可がほしい」を届ける（AGV は動かさない）。仮のローダーと装置が、受け渡しを終えたと知らせてくる
        await system.Events.PublishAsync(Permission("loader:LD0001", TransferSide.Load), Token);
        await system.AfterWorkAsync(Token);
        Assert.True(await TestWait.EventuallyAsync(() => system.WorkLedger.Works().Single().Location is InAgv));
        await system.Events.PublishAsync(Permission("device:AA0001", TransferSide.Unload), Token);
        await system.AfterWorkAsync(Token);
        Assert.True(await TestWait.EventuallyAsync(() => system.WorkLedger.Works().Single().Location is OnDevice));
        await system.WhenSimulatorIdleAsync();
        await system.AfterWorkAsync(Token);

        Assert.Equal(new OnDevice(Aa1, DeviceWorkPhase.Processing), system.WorkLedger.Works().Single().Location); // 加工の段階は知らないまま
        Assert.Empty(system.WorkLedger.Acceptances()); // 積んだあとのローダーの「受け入れできる」も、受けない
        var delivered = await DeliveredAsync(system, 8);
        Assert.Equal(
            [
                new HostTransportProgressReport(C1, HostTransportProgress.Loaded),
                new HostWorkLocationReport(W1, HostWorkPlace.Of(WorkAcceptor.Loader(Ld1)), HostWorkPlace.Agv),
                new HostTransportProgressReport(C1, HostTransportProgress.Unloaded),
                new HostWorkLocationReport(W1, HostWorkPlace.Agv, HostWorkPlace.Of(WorkAcceptor.Device(Aa1))),
            ],
            delivered.Skip(4)); // 起動したときの停止と、頼みを受けたときの3つのあと
    }

    [Fact]
    public async Task 仮の上位から搬送を頼み運び終えるまでの報告が順に仮の上位へ届く()
    {
        await SeedSiteAsync();
        var system = await StartAsync("Standard");
        var host = Assert.IsType<WorkHostLinkPart.Linked>(system.WorkHostLink).SimulatedHost;

        // 仮の上位の入り口から頼む（後始末＝イベントを届けるのは、入り口が行う）
        var answer = await host.RequestTransportAsync(FromLoader(C1), Token);

        Assert.Equal(new HostRequestAccepted(HostWaitingReason.OperationStopped), answer);
        var transport = Assert.Single(system.Dispatching.ListTransports()).Transport;
        var number = Assert.Single(system.WorkLedger.Works()).Number;
        TransferPermissionRequested Permission(string endpoint, TransferSide side) =>
            new(EventMetadata.Start($"transport:{transport}", TimeProvider.System), transport, HostLinkTransports.WorkRequester, [number.CargoRef], endpoint, side);

        // 運ぶ：配車の知らせ（積む許可がほしい、降ろす許可がほしい、完了した）を届けて、AGV の走行の代わりにする。受け渡しは、仮のローダーと装置が終える
        await system.Events.PublishAsync(Permission("loader:LD0001", TransferSide.Load), Token);
        await system.AfterWorkAsync(Token);
        Assert.True(await TestWait.EventuallyAsync(() => system.WorkLedger.Works().Single().Location is InAgv));
        await system.Events.PublishAsync(Permission("device:AA0001", TransferSide.Unload), Token);
        await system.AfterWorkAsync(Token);
        Assert.True(await TestWait.EventuallyAsync(() => system.WorkLedger.Works().Single().Location is OnDevice));
        await system.WhenSimulatorIdleAsync();
        await system.AfterWorkAsync(Token);
        await system.Events.PublishAsync(new TransportCompleted(EventMetadata.Start($"transport:{transport}", TimeProvider.System), transport, HostLinkTransports.WorkRequester), Token);
        await system.AfterWorkAsync(Token);

        Assert.True(await TestWait.EventuallyAsync(() => host.Received.Count >= 9), $"仮の上位に届いた報告が {host.Received.Count} 件です。");
        Assert.Equal(
            [
                StoppedOnLaunch,
                new HostWorkLocationReport(W1, HostWorkPlace.Outside, HostWorkPlace.Of(WorkAcceptor.Loader(Ld1))),
                new HostTransportProgressReport(C1, HostTransportProgress.Accepted),
                new HostTransportProgressReport(C1, HostTransportProgress.Waiting, HostWaitingReason.OperationStopped),
                new HostTransportProgressReport(C1, HostTransportProgress.Loaded),
                new HostWorkLocationReport(W1, HostWorkPlace.Of(WorkAcceptor.Loader(Ld1)), HostWorkPlace.Agv),
                new HostTransportProgressReport(C1, HostTransportProgress.Unloaded),
                new HostWorkLocationReport(W1, HostWorkPlace.Agv, HostWorkPlace.Of(WorkAcceptor.Device(Aa1))),
                new HostTransportProgressReport(C1, HostTransportProgress.Completed),
            ],
            host.Received.Select(r => r.Content));
        Assert.Equal(Enumerable.Range(1, 9).Select(i => (long)i), host.Received.Select(r => r.Sequence)); // 連番は、1 から順に
        Assert.Empty(LinkOf(system).Transports()); // 終わった頼みは、今ある搬送に数えない
    }

    [Fact]
    public async Task スタンダードではワークが使っているを今あるところと運んでいる途中だけで数える()
    {
        await SeedSiteAsync();
        var system = await StartAsync("Standard");
        var host = Assert.IsType<WorkHostLinkPart.Linked>(system.WorkHostLink).SimulatedHost;
        Assert.IsType<HostRequestAccepted>(await host.RequestTransportAsync(FromLoader(C1), Token));
        var transport = Assert.Single(system.Dispatching.ListTransports()).Transport;
        var number = Assert.Single(system.WorkLedger.Works()).Number;

        // 搬送先の装置 AA0001 は、そこへ運んでいる途中。ローダー LD0001 には、今ワークがある
        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await system.WorkSettings.RemoveDeviceSettingAsync(Aa1, Token));
        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await system.WorkSettings.RemoveLoaderAsync(Ld1, Token));

        // 積んだ（AGV の中）：入庫のもとのローダー（インテグレーテッドなら「戻る予定」）は、もう数えない。搬送先は、まだ運んでいる途中
        await system.Events.PublishAsync(
            new TransferPermissionRequested(EventMetadata.Start($"transport:{transport}", TimeProvider.System), transport, HostLinkTransports.WorkRequester, [number.CargoRef], "loader:LD0001", TransferSide.Load), Token);
        await system.AfterWorkAsync(Token);
        Assert.True(await TestWait.EventuallyAsync(() => system.WorkLedger.Works().Single().Location is InAgv));
        Assert.Equal(WorkSettingChangeResult.UsedByWorks, await system.WorkSettings.RemoveDeviceSettingAsync(Aa1, Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await system.WorkSettings.UpdateLoaderAsync(new LoaderRegistration(Ld1, L), new LoaderWorkSetting(WorkForm.Framed, WorkForm.Framed, 2), new HashSet<PanelId> { L, D }, Token));
    }

    [Fact]
    public void ワークが使っているの数え方はインテグレーテッドなら予定も数え上位と連携しているなら今あるものと運んでいる途中だけにする()
    {
        IReadOnlyCollection<WorkAcceptor> onTheWayTo = [WorkAcceptor.Device(Aa1)];

        Assert.Same(WorkUsageCounting.PresentAndPlanned, WorkHostLinkPart.UsageCountingFor(HostLinkMode.Integrated, () => onTheWayTo));
        Assert.Same(onTheWayTo, Assert.IsType<WorkUsageCounting.CountingPresence>(WorkHostLinkPart.UsageCountingFor(HostLinkMode.Standard, () => onTheWayTo)).OnTheWayTo());
        Assert.Same(onTheWayTo, Assert.IsType<WorkUsageCounting.CountingPresence>(WorkHostLinkPart.UsageCountingFor(HostLinkMode.Connected, () => onTheWayTo)).OnTheWayTo());
        Assert.Throws<ArgumentOutOfRangeException>(() => WorkHostLinkPart.UsageCountingFor((HostLinkMode)99, () => onTheWayTo));
    }

    [Theory]
    [InlineData("Standard")]
    [InlineData("Connected")]
    public async Task 上位と連携しているときは画面へワークの中身を送らずIDと場所だけを送る(string workMode)
    {
        await SeedSiteAsync();
        var system = await StartAsync(workMode);
        var host = Assert.IsType<WorkHostLinkPart.Linked>(system.WorkHostLink).SimulatedHost;
        Assert.IsType<HostRequestAccepted>(await host.RequestTransportAsync(FromLoader(C1), Token));

        // ワークの一覧：段階・レシピ・サイズ・優先度・工程の数を送らない。レシピとサイズの一覧、入庫の指定をするもとも送らない
        var works = WorksSnapshot.From(1, system.ReadWorks());
        var work = Assert.Single(works.Works);
        Assert.Equal(("W-1", new WorkLocationWire("loader", "LD0001"), "heldByHost"), (work.Id, work.Location, work.Stage));
        Assert.True(works.ContentsHeldByHost);
        Assert.Equal("heldByHost", works.DesignationSource);
        Assert.Equal("byHost", works.ScreenDesignation); // 指定は上位がする（画面からは指定しない）
        Assert.Empty(works.Recipes);
        Assert.Empty(works.Sizes);

        // 搬送の一覧：運んでいるワークは ID だけ
        var carried = Assert.Single(system.ReadTransports()).Work;
        Assert.NotNull(carried);
        Assert.Equal(("W-1", true), (carried.Id, carried.ContentsHeldByHost));

        // 設定の画面：レシピの一覧と、入庫の指定をするもとを送らない（装置のワークの設定とローダーは送る）
        var configuration = ConfigurationSnapshot.From(1, system.ReadScreenConfiguration());
        Assert.Equal("heldByHost", configuration.WorkDesignationSource);
        Assert.Empty(configuration.Recipes);
        Assert.Equal("AA0001", Assert.Single(configuration.DeviceWorkSettings).SerialNumber);
        Assert.Equal("LD0001", Assert.Single(configuration.Loaders).SerialNumber);
    }

    [Fact]
    public async Task インテグレーテッドでは画面へワークの中身を今までどおり送る()
    {
        await SeedSiteAsync();
        var system = await StartAsync(null);
        Assert.IsType<WorkEntered>(await system.WorkLedger.ReportEnteredAsync(Ld1, ReadWorkId.Of(W1), Token));

        var works = WorksSnapshot.From(1, system.ReadWorks());

        Assert.Equal("awaiting", Assert.Single(works.Works).Stage);
        Assert.False(works.ContentsHeldByHost);
        Assert.Equal("screen", works.DesignationSource);
        Assert.Equal("screen", ConfigurationSnapshot.From(1, system.ReadScreenConfiguration()).WorkDesignationSource);
        Assert.Equal(WorkContentsHolder.System, system.WorkHostLink.WorkContents);
    }

    [Fact]
    public async Task スタンダードのワークも画面から所在を手直しでき所在の変化を上位へ報告する()
    {
        await SeedSiteAsync();
        var system = await StartAsync("Standard");
        var host = Assert.IsType<WorkHostLinkPart.Linked>(system.WorkHostLink).SimulatedHost;
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        Assert.IsType<HostRequestAccepted>(await host.RequestTransportAsync(FromLoader(C1), Token));
        var transport = Assert.Single(system.Dispatching.ListTransports()).Transport;
        var number = Assert.Single(system.WorkLedger.Works()).Number;

        // ローダーの上（異常でない）は、直せない
        var notAbnormal = await OperateAsync(client, "/works/W-1/location", """{ "kind": "device", "serialNumber": "AA0001" }""");

        // 積んだ（AGV の中）ところで、人が現物を確かめて、装置の上に直す
        await system.Events.PublishAsync(
            new TransferPermissionRequested(EventMetadata.Start($"transport:{transport}", TimeProvider.System), transport, HostLinkTransports.WorkRequester, [number.CargoRef], "loader:LD0001", TransferSide.Load), Token);
        await system.AfterWorkAsync(Token);
        Assert.True(await TestWait.EventuallyAsync(() => system.WorkLedger.Works().Single().Location is InAgv));
        var withSteps = await OperateAsync(client, "/works/W-1/location", """{ "kind": "device", "serialNumber": "AA0001", "phase": "finished", "completedSteps": 1 }""");
        var unknownPlace = await OperateAsync(client, "/works/W-1/location", """{ "kind": "device", "serialNumber": "AA0009" }""");
        var corrected = await OperateAsync(client, "/works/W-1/location", """{ "kind": "device", "serialNumber": "AA0001" }""");

        Assert.Equal((HttpStatusCode.OK, "notAbnormal"), notAbnormal);
        Assert.Equal((HttpStatusCode.BadRequest, "invalid"), withSteps); // 工程の進み具合は、持たせない
        Assert.Equal((HttpStatusCode.OK, "placeNotConfigured"), unknownPlace);
        Assert.Equal((HttpStatusCode.OK, "corrected"), corrected);
        var work = Assert.Single(system.WorkLedger.Works());
        Assert.Equal((new OnDevice(Aa1, DeviceWorkPhase.Processing), WorkForm.Framed), (work.Location, work.Form)); // 加工の段階は知らないので、加工中。形は、装置の出す形
        Assert.True(await TestWait.EventuallyAsync(() => host.Received.Any(r => r.Content == new HostWorkLocationReport(W1, HostWorkPlace.Agv, HostWorkPlace.Of(WorkAcceptor.Device(Aa1))))),
            "手直しした所在の変化が、上位へ届いていません。");
    }

    [Fact]
    public async Task 上位はHTTPの窓口からキーを付けて搬送を頼み問い合わせ取りやめられる()
    {
        await SeedSiteAsync();
        var system = await StartAsync("Standard", configuration => configuration["HostLink:ApiKey"] = "secret-key");
        var client = await ServeAsync(system);
        async Task<(HttpStatusCode Status, string Body)> AskAsync(HttpMethod method, string path, string? json = null)
        {
            using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            request.Headers.Add("X-FlowHub-Key", "secret-key");
            if (json is not null)
            {
                request.Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            }

            using var response = await client.SendAsync(request, Token);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(Token));
        }

        var requested = await AskAsync(HttpMethod.Post, "/host/works/transports", """{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "AA0001" }, "source": { "kind": "loader", "serialNumber": "LD0001" } }""");
        var again = await AskAsync(HttpMethod.Post, "/host/works/transports", """{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "AA0001" }, "source": { "kind": "loader", "serialNumber": "LD0001" } }""");
        var unreadable = await AskAsync(HttpMethod.Post, "/host/works/transports", """{ "commandId": "C-2" }""");
        var transports = await AskAsync(HttpMethod.Get, "/host/works/transports");
        var locations = await AskAsync(HttpMethod.Get, "/host/works/locations");
        var canceled = await AskAsync(HttpMethod.Post, "/host/works/cancellations", """{ "commandId": "C-1" }""");
        var unknown = await AskAsync(HttpMethod.Post, "/host/works/cancellations", """{ "commandId": "C-9" }""");
        var takenOut = await AskAsync(HttpMethod.Post, "/host/works/removals", """{ "workId": "W-1" }""");

        Assert.Equal((HttpStatusCode.OK, """{"result":"accepted","waiting":"operationStopped"}"""), requested);
        Assert.Equal(requested, again); // 同じコマンド ID の頼みは、2度運ばずに前の答えを返す
        Assert.Equal((HttpStatusCode.BadRequest, """{"result":"refused","reason":"unreadable"}"""), unreadable);
        Assert.Equal(
            (HttpStatusCode.OK, """{"transports":[{"commandId":"C-1","workId":"W-1","source":{"kind":"loader","serialNumber":"LD0001"},"destination":{"kind":"device","serialNumber":"AA0001"},"progress":"waiting","waiting":"operationStopped"}]}"""),
            transports);
        Assert.Equal((HttpStatusCode.OK, """{"works":[{"workId":"W-1","place":{"kind":"loader","serialNumber":"LD0001"}}]}"""), locations);
        Assert.Equal((HttpStatusCode.OK, """{"result":"canceled"}"""), canceled);
        Assert.Equal((HttpStatusCode.OK, """{"result":"unknownCommand"}"""), unknown);
        Assert.Equal((HttpStatusCode.OK, """{"result":"removed"}"""), takenOut);
        Assert.Empty(system.Dispatching.ListTransports());
        Assert.Empty(system.WorkLedger.Works());
        Assert.True(await TestWait.EventuallyAsync(() => system.Notices.Recent.Any(n => n.Title == "上位システムから読めない頼みが届きました")));
    }

    [Fact]
    public async Task スタンダードではAGVの一覧の問い合わせに答えAGVの異常を警報として上位へ報告する()
    {
        await SeedSiteAsync();
        var agv = new AgvSerialNumber("AG0001");
        var options = Database;
        var trafficStore = await TrafficDatabase.OpenAsync(b => Databases.Configure(b, options, TrafficDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        await trafficStore.AddAgvAsync(agv, "small", Token);
        var dispatchingStore = await DispatchingDatabase.OpenAsync(b => Databases.Configure(b, options, DispatchingDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        await dispatchingStore.AddAgvAsync(agv, "small", CarrierX, Token);
        var system = await StartAsync("Standard");

        // AGV の一覧は、交通整理が持つ AGV の様子（位置リセットの前なので、位置はわからない）
        var listed = Assert.Single(LinkOf(system).Agvs());
        var view = Assert.Single(system.Traffic.ListAgvs());
        Assert.Equal((agv, AgvPosition.Unknown, view.State, view.Control), (listed.Agv, listed.Position, listed.State, listed.Control));

        // 交通整理の「異常になった」を、本物と同じ購読で受けて、警報として報告する
        await system.Events.PublishAsync(new AgvFaulted(EventMetadata.Start($"agv:{agv}", TimeProvider.System), agv), Token);
        await system.AfterWorkAsync(Token);

        var delivered = await DeliveredAsync(system, 2);
        Assert.Equal(2, delivered.Count);
        Assert.Equal(StoppedOnLaunch, delivered[0]);
        var alarm = Assert.IsType<HostAlarmReport>(delivered[1]);
        Assert.Equal(HostAlarm.AgvError, alarm.Alarm);
        Assert.Contains("AG0001", alarm.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public void 報告の帳面の上限と送り直す間隔は設定で決め上限が1件より少なければ設定の誤りにする()
    {
        var configuration = new ConfigurationManager();
        var defaults = FlowHubSettings.Read(configuration, _directory);
        configuration["HostLink:ReportCapacity"] = "500";
        configuration["HostLink:ReportRetryAfter"] = "00:00:30";
        configuration["External:CallTimeout"] = "00:00:05";
        var written = FlowHubSettings.Read(configuration, _directory);

        Assert.Equal((10_000, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(10)), (defaults.HostReports.Capacity, defaults.HostReports.RetryInterval, defaults.HostReports.SendTimeout));
        Assert.Equal((500, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(5)), (written.HostReports.Capacity, written.HostReports.RetryInterval, written.HostReports.SendTimeout));

        configuration["HostLink:ReportCapacity"] = "0";
        Assert.Throws<ArgumentOutOfRangeException>(() => FlowHubSettings.Read(configuration, _directory).HostReports);
    }

    [Fact]
    public async Task 報告を捨てたことと上位へ送れなくなったことを画面で知らせる()
    {
        await SeedSiteAsync();
        var system = await StartAsync("Standard", configuration => configuration["HostLink:ReportCapacity"] = "2");
        var sink = Assert.IsType<WorkHostLinkPart.Linked>(system.WorkHostLink).SimulatedHost;
        Assert.Equal([StoppedOnLaunch], await DeliveredAsync(system, 1)); // 起動したときの停止は、届けてから数え始める
        sink.Fail = true; // 仮の上位に、届かなくする

        Assert.IsType<HostRequestAccepted>(await LinkOf(system).RequestTransportAsync(FromLoader(C1), Token)); // 報告が3件（所在、受けた、待っている）
        Assert.True(await TestWait.EventuallyAsync(() => sink.Attempts > 0));
        await system.AfterWorkAsync(Token);

        Assert.True(await TestWait.EventuallyAsync(() => system.Notices.Recent.Any(n => n.Title.Contains("上位へ報告を送れません", StringComparison.Ordinal))));
        var dropped = Assert.Single(system.Notices.Recent, n => n.Title.Contains("上位への報告を捨てました", StringComparison.Ordinal));
        Assert.Contains("1 件", dropped.Detail, StringComparison.Ordinal);
        Assert.Contains("HostLink:ReportCapacity", dropped.Detail, StringComparison.Ordinal);
    }

    /// <summary>モードを変えて再起動したときに出す知らせ（docs/domain/host-link.md「モードを変えたとき」）。</summary>
    private static IReadOnlyList<Notice> ModeChangeNotices(FlowHubSystem system) =>
        [.. system.Notices.Recent.Where(n => n.Title == FlowHubSystem.WorkModeChangedTitle)];

    [Fact]
    public async Task ワークの搬送のモードを変えて再起動したら前のモードの受け入れできるの知らせを捨て画面で1回知らせる()
    {
        await SeedSiteAsync();
        var integrated = await StartAsync(workMode: null);
        Assert.True(await TestWait.EventuallyAsync(() => integrated.WorkLedger.Acceptances().Count == 2)); // 装置とローダーの「受け入れできる」
        Assert.Empty(ModeChangeNotices(integrated)); // 初めての起動では、捨てるものがないので知らせない
        integrated.Dispose();
        _system = null;

        var standard = await StartAsync("Standard");

        var notice = Assert.Single(ModeChangeNotices(standard));
        Assert.Contains("インテグレーテッド", notice.Detail, StringComparison.Ordinal);
        Assert.Contains("スタンダード", notice.Detail, StringComparison.Ordinal);
        Assert.Contains("知らせの覚え（2 件）", notice.Detail, StringComparison.Ordinal);
        Assert.Contains("入庫の前の指定（0 件）", notice.Detail, StringComparison.Ordinal);
        Assert.Equal(NoticeAudience.WithPermission(PermissionName.ViewWorks), notice.Audience);
        Assert.Empty(standard.WorkLedger.Acceptances());
        standard.Dispose();
        _system = null;

        var again = await StartAsync("Standard");

        Assert.Single(ModeChangeNotices(again)); // 同じモードのまま再起動したら、もう知らせない（前の知らせが残っているだけ）
    }
}
