using FlowHub.Api.Composition;
using FlowHub.Api.Composition.Screens;
using FlowHub.Api.Database;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Infrastructure;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Infrastructure;
using FlowHub.HostLink.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Infrastructure;
using FlowHub.Works.Contracts;
using FlowHub.Works.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>
/// 組み立てのテスト：ワークの搬送のモードがコネクテッド（docs/domain/host-link.md「コネクテッドの中身」）。
/// スタンダードの動きに上乗せして、装置とローダーの知らせを、上位との連携が受けるだけ受けて覚え、搬送先の装置が受け入れできない頼みと、
/// 搬送元の装置の加工が終わっていない頼みを待たせる。上位は仮の上位、装置とローダーは仮の相手。
/// 現場：ローダー LD0001（パネル L。そのままで入庫、フレームで出庫）、装置 AA0001（パネル D。そのまま → フレーム）。
/// </summary>
public sealed class FlowHubSystemWorkConnectedTests : FlowHubSystemTestBase
{
    private static readonly PanelId L = new("L");
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Aa1 = new("AA0001");
    private static readonly WorkId W1 = new("W-1");
    private static readonly WorkId W2 = new("W-2");
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly HostCommandId C2 = new("C-2");
    private static readonly HostCommandId C3 = new("C-3");

    /// <summary>ワークを、ローダーから装置 AA0001 へ（知らない ID なので、搬送元を添える）。</summary>
    private static HostWorkTransportRequest ToAa1(HostCommandId command, WorkId work) =>
        new(command, work, WorkAcceptor.Device(Aa1)) { Source = HostRequestedSource.At(WorkAcceptor.Loader(Ld1)) };

    /// <summary>マップ（A に、L と D の受け渡しパネルがつながる）、装置とローダーとそのワークの設定、キャリアの種類を DB に入れる。</summary>
    private async Task SeedSiteAsync()
    {
        var options = Database;
        void Configure(Microsoft.EntityFrameworkCore.DbContextOptionsBuilder b, string schema) => Databases.Configure(b, options, schema);
        Task Initialize(Microsoft.EntityFrameworkCore.DbContext c, CancellationToken t) => Databases.InitializeAsync(c, options, t);

        var map = await MapDatabase.OpenAsync(b => Configure(b, MapDatabase.Schema), Initialize, Token);
        await map.PublishAsync(MapSnapshot.Create(
            [new Panel(A, PanelType.Normal, false), new Panel(L, PanelType.Transfer, false), new Panel(D, PanelType.Transfer, false)],
            [new Connection(A, L, 800, new Heading(0), false), new Connection(A, D, 800, new Heading(90), false)],
            drawing: new MapDrawing(1000, new Dictionary<PanelId, PanelPlacement>
            {
                [A] = new(new GridPosition(0, 1), CrossOffset.None, PanelOutline.None),
                [L] = new(new GridPosition(0, 0), CrossOffset.None, PanelOutline.None),
                [D] = new(new GridPosition(1, 1), CrossOffset.None, PanelOutline.None),
            })).Snapshot!, TestContext.Current.CancellationToken);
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

    /// <summary>コネクテッドで起動する（上位は仮の上位。仮の装置の加工の時間は、渡した長さ）。</summary>
    private async Task<FlowHubSystem> StartAsync(string processingDelay = "00:01:00", string? consumableMode = null, string? holdLimit = null)
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        configuration["HostLink:WorkMode"] = "Connected";
        configuration["HostLink:ConsumableMode"] = consumableMode;
        configuration["HostLink:HoldLimit"] = holdLimit;
        configuration["Simulator:DeviceTransferDelay"] = "00:00:00.050";
        configuration["Simulator:WorkProcessingDelay"] = processingDelay;
        configuration["Simulator:UseHost"] = "true"; // 上位の代わりに、仮の上位が報告を受ける（上位の URL とキーは要らない）
        _system = await FlowHubSystem.StartAsync(FlowHubSettings.Read(configuration, _directory), TimeProvider.System, _loggerFactory, Token);
        return _system;
    }

    private static WorkHostLinkPart.Linked LinkedOf(FlowHubSystem system) => Assert.IsType<WorkHostLinkPart.Linked>(system.WorkHostLink);

    /// <summary>画面へ送る、コネクテッドの見える化の今の様子。</summary>
    private static WorkWatchSnapshot WatchOf(FlowHubSystem system) => system.WorkHostLink.Watch().ToSnapshot(1);

    /// <summary>その頼みの、上位の問い合わせに答える今の様子（終わっていれば null）。</summary>
    private static HostTransportStatus? StatusOf(FlowHubSystem system, HostCommandId command) => LinkedOf(system).Link.Transports().SingleOrDefault(t => t.Command == command);

    /// <summary>
    /// 配車の「許可がほしい」を届けて、AGV の走行の代わりにする。受け渡しは、仮のローダーと装置が終える（ワークの所在が変わるまで待つ）。
    /// </summary>
    private static async Task TransferAsync(FlowHubSystem system, TransportId transport, WorkId work, string endpoint, TransferSide side)
    {
        var record = system.WorkLedger.Works().Single(w => w.Id == work);
        await system.Events.PublishAsync(
            new TransferPermissionRequested(EventMetadata.CreateRoot($"transport:{transport}", TimeProvider.System), transport, HostLinkTransports.WorkRequester, [record.Number.CargoRef], endpoint, side),
            Token);
        await SettleAsync(system);
        Assert.True(
            await TestWait.EventuallyAsync(() => system.WorkLedger.Works().Single(w => w.Id == work).Location != record.Location),
            $"ワーク {work} の受け渡し（{endpoint}、{side}）が終わりません。");
        await SettleAsync(system);
    }

    /// <summary>配車の「完了した」を届ける。仮の相手の知らせの後始末と重なることがあるので、頼みが終わるまで待つ。</summary>
    private static async Task CompleteAsync(FlowHubSystem system, TransportId transport, HostCommandId command)
    {
        await system.Events.PublishAsync(new TransportCompleted(EventMetadata.CreateRoot($"transport:{transport}", TimeProvider.System), transport, HostLinkTransports.WorkRequester), Token);
        await SettleAsync(system);
        Assert.True(await TestWait.EventuallyAsync(() => StatusOf(system, command) is null), $"{command} が終わりません。");
    }

    /// <summary>そのワークを運んでいる、上位の頼みの搬送（配車の搬送の番号）。</summary>
    private static TransportId TripOf(FlowHubSystem system, WorkId work)
    {
        var number = system.WorkLedger.Works().Single(w => w.Id == work).Number;
        return system.WorkHostLink.ActiveTrips().Single(t => t.Value == number).Key;
    }

    private static IReadOnlyList<HostTransportProgressReport> ProgressOf(FlowHubSystem system, HostCommandId command) =>
        [.. LinkedOf(system).SimulatedHost.Received.Select(r => r.Content).OfType<HostTransportProgressReport>().Where(p => p.Command == command)];

    [Fact]
    public async Task ワークのコネクテッドを選ぶとスタンダードと同じに上位との連携を組み込み装置とローダーの知らせを上位との連携が受けて覚える()
    {
        await SeedSiteAsync();

        var system = await StartAsync();

        Assert.IsType<WorkPlanningPart.LeftToHost>(system.WorkPlanning);
        Assert.IsType<ToolPlanningPart.BuiltIn>(system.ToolPlanning); // 消耗品は、インテグレーテッドのまま（2つの設定は独立）
        Assert.False(system.WorkHostLink.HostRoleOnScreen); // 画面の出し分けは、スタンダードと同じ
        Assert.Equal(new HostLinkStatus("connected", "integrated", "connected") { WorkLinked = true, SendsReports = true }, system.ReadHostLink().ToStatus());
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains("HostLink:", StringComparison.Ordinal));

        // 仮の装置とローダーの、起動したときの「受け入れできる」は、ワークの記録へは渡さず、上位との連携が覚える
        Assert.Empty(system.WorkLedger.Acceptances());
        Assert.Equal(
            new WorkWatchSnapshot(1, [new WatchedDeviceWire("AA0001", "heard", "neverHeard", true, [], [])], [new WatchedLoaderWire("LD0001", "heard", true, [])], []), // 「加工が終わった」は、まだ一度も来ていない
            WatchOf(system));
    }

    [Fact]
    public async Task 消耗品のコネクテッドはまだ選べず起動を止める()
    {
        await SeedSiteAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(consumableMode: "Connected"));

        Assert.Contains("HostLink:ConsumableMode", exception.Message, StringComparison.Ordinal);
        Assert.Contains("まだ作っていない", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 待たせる期限を過ぎた頼みは知らせを待たずに配車へ頼み画面のメッセージと上位への警報で知らせる()
    {
        await SeedSiteAsync();
        var system = await StartAsync(holdLimit: "00:00:02"); // 実時間で待つ。短すぎると、重いときに 2個めを頼んだ直後の確かめより先に期限が来る
        var host = LinkedOf(system).SimulatedHost;

        // 1個めが、装置の「受け入れできる」の知らせを押さえる。2個めは、次の知らせを待つ（装置は、もう知らせない）
        Assert.IsType<HostRequestAccepted>(await host.RequestTransportAsync(ToAa1(C1, W1), Token));
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.DestinationNotAccepting), await host.RequestTransportAsync(ToAa1(C2, W2), Token));
        Assert.Single(system.Dispatching.ListTransports());

        // 期限（2 秒）を過ぎたら、スタンダードと同じに、配車へ頼む
        Assert.True(await TestWait.EventuallyAsync(() => system.Dispatching.ListTransports().Count == 2, attempts: 200), "期限を過ぎても、配車へ頼んでいません。");
        Assert.True(await TestWait.EventuallyAsync(() => WatchOf(system).Waiting.Count == 0), "待たせている頼みが、残っています。"); // 頼みの覚えは、配車へ頼んだあとに入れ替わる
        const string title = "待たせる期限を過ぎたので、装置の知らせを待たずに運びます";
        Assert.True(await TestWait.EventuallyAsync(() => system.Notices.Recent.Any(n => n.Title == title)), "画面のメッセージが出ていません。");
        var notice = system.Notices.Recent.Single(n => n.Title == title);
        Assert.Contains("C-2", notice.Detail, StringComparison.Ordinal);
        Assert.Contains("HostLink:HoldLimit", notice.Detail, StringComparison.Ordinal);
        Assert.True(
            await TestWait.EventuallyAsync(() => host.Received.Any(r => r.Content is HostAlarmReport { Alarm: HostAlarm.HoldLimitPassed } alarm && alarm.Detail.Contains("C-2", StringComparison.Ordinal))),
            "上位へ、警報が届いていません。");
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains("HostLink:HoldLimit", StringComparison.Ordinal) && entry.Message.Contains("使えない", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 中断した上位の頼みの搬送はやり直しを断るので1回の知らせで2個が同じ装置へ向かわない()
    {
        await SeedSiteAsync();
        var system = await StartAsync();
        var host = LinkedOf(system).SimulatedHost;
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        // 1個めが、装置の「受け入れできる」の知らせ（1回）を押さえる。2個めは、次の知らせを待つ
        Assert.IsType<HostRequestAccepted>(await host.RequestTransportAsync(ToAa1(C1, W1), Token));
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.DestinationNotAccepting), await host.RequestTransportAsync(ToAa1(C2, W2), Token));
        var first = TripOf(system, W1);

        // 1個めの搬送が中断した：押さえていた知らせを手放し、待っていた2個めが、その知らせで運ばれる
        await system.Events.PublishAsync(new TransportInterrupted(EventMetadata.CreateRoot($"transport:{first}", TimeProvider.System), first, HostLinkTransports.WorkRequester), Token);
        await SettleAsync(system);
        Assert.True(await TestWait.EventuallyAsync(() => system.Dispatching.ListTransports().Count == 2), "待っていた頼みを、配車へ頼んでいません。");
        Assert.Equal(HostTransportProgress.Interrupted, StatusOf(system, C1)!.Progress); // 中断は、上位へ報告する

        // 画面から、1個めを「やり直す」：上位の頼みの搬送なので、サーバーが断る（配車へは頼まない。上位の次の頼みを待つ）
        var retried = await OperateAsync(client, $"/transports/{first.Value}/retry", "{}");

        Assert.Equal((System.Net.HttpStatusCode.OK, "hostRequested"), retried);
        Assert.Equal(HostTransportProgress.Interrupted, StatusOf(system, C1)!.Progress); // やり直していない
        var listed = system.Dispatching.ListTransports().Single(t => t.Transport == first);
        Assert.True(TransportSnapshot.From(listed, null, n => n).HostRequested); // 画面は「やり直す」を出さない

        // 知らない搬送のやり直しは、今までどおり 404
        Assert.Equal((System.Net.HttpStatusCode.OK, "notFound"), await OperateAsync(client, "/transports/999/retry", "{}"));
    }

    [Fact]
    public async Task 待たせている上位の頼みを画面から取りやめられ取りやめたことを上位へ報告する()
    {
        await SeedSiteAsync();
        var system = await StartAsync();
        var host = LinkedOf(system).SimulatedHost;
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        Assert.IsType<HostRequestAccepted>(await host.RequestTransportAsync(ToAa1(C1, W1), Token)); // 知らせを押さえて、配車へ頼んだ
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.DestinationNotAccepting), await host.RequestTransportAsync(ToAa1(C2, W2), Token)); // 待たせている

        var invalid = await OperateAsync(client, "/transports/held/cancel", """{ "commandId": " " }""");
        var missing = await OperateAsync(client, "/transports/held/cancel", "{}");
        var unknown = await OperateAsync(client, "/transports/held/cancel", """{ "commandId": "C-9" }""");
        var notHeld = await OperateAsync(client, "/transports/held/cancel", """{ "commandId": "C-1" }""");
        var canceled = await OperateAsync(client, "/transports/held/cancel", """{ "commandId": "C-2" }""");
        var again = await OperateAsync(client, "/transports/held/cancel", """{ "commandId": "C-2" }""");

        Assert.Equal((System.Net.HttpStatusCode.BadRequest, "invalid"), invalid);
        Assert.Equal((System.Net.HttpStatusCode.BadRequest, "invalid"), missing);
        Assert.Equal((System.Net.HttpStatusCode.OK, "unknownCommand"), unknown);
        Assert.Equal((System.Net.HttpStatusCode.OK, "notHeld"), notHeld); // もう配車へ頼んだ頼みは、搬送の番号で取りやめる
        Assert.Equal((System.Net.HttpStatusCode.OK, "canceled"), canceled);
        Assert.Equal((System.Net.HttpStatusCode.OK, "notHeld"), again);
        Assert.Empty(WatchOf(system).Waiting);
        Assert.NotNull(StatusOf(system, C1)); // 配車へ頼んだ頼みは、そのまま
        Assert.Null(StatusOf(system, C2));
        Assert.True(
            await TestWait.EventuallyAsync(() => host.Received.Any(r => r.Content == new HostTransportProgressReport(C2, HostTransportProgress.Canceled))),
            "取りやめたことが、上位へ届いていません。");

        // ログインしていなければ、取りやめられない
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        using var denied = await anonymous.PostAsync(new Uri("/transports/held/cancel", UriKind.Relative), new StringContent("""{ "commandId": "C-1" }""", System.Text.Encoding.UTF8, "application/json"), Token);
        Assert.Equal(System.Net.HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task 上位と連携していなければ待たせている頼みはないので画面からの取りやめは知らない頼みと答える()
    {
        await SeedSiteAsync();
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        _system = await FlowHubSystem.StartAsync(FlowHubSettings.Read(configuration, _directory), TimeProvider.System, _loggerFactory, Token);
        var client = await ServeSignedInScreenAsync(_system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        Assert.Equal((System.Net.HttpStatusCode.OK, "unknownCommand"), await OperateAsync(client, "/transports/held/cancel", """{ "commandId": "C-1" }"""));
    }

    [Fact]
    public async Task 待たせる期限の設定が誤っていたら既定の30分で動きログと画面で知らせる()
    {
        await SeedSiteAsync();

        var system = await StartAsync(holdLimit: "00:00:00");

        Assert.Contains(system.Notices.Recent, n => n.Title == "設定の誤り" && n.Detail.Contains("HostLink:HoldLimit", StringComparison.Ordinal) && n.Detail.Contains("1800 秒", StringComparison.Ordinal));
        Assert.Contains(_logs.Entries, entry => entry.Message.Contains("HostLink:HoldLimit", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 搬送先が受け入れできない頼みと加工が終わっていない頼みを待たせ知らせが来たら運び報告が順に仮の上位へ届く()
    {
        await SeedSiteAsync();
        var system = await StartAsync(processingDelay: "00:00:01.500");
        var host = LinkedOf(system).SimulatedHost;

        // 1個め：装置の「受け入れできる」の知らせを押さえて、配車へ頼む（起動したときは、運転が停止）
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.OperationStopped), await host.RequestTransportAsync(ToAa1(C1, W1), Token));
        var first = TripOf(system, W1);

        // 2個め：知らせは1回で1個なので、受けるが、積まずに待つ（配車へ頼まない）
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.DestinationNotAccepting), await host.RequestTransportAsync(ToAa1(C2, W2), Token));
        Assert.Single(system.Dispatching.ListTransports());
        Assert.Equal(new OnLoader(Ld1), system.WorkLedger.Works().Single(w => w.Id == W2).Location);
        Assert.Equal(
            [new WaitingTransportWire("C-2", "W-2", new WatchedPlaceWire("loader", "LD0001"), new WatchedPlaceWire("device", "AA0001"), "destinationNotAccepting")],
            WatchOf(system).Waiting);

        // 装置 AA0001 は、「加工が終わった」も送る装置（前に、知らせを受けたことがある。待たせるかは、知らせの種類ごとに見る）。
        // ローダーにある W-2 の「加工が終わった」は、記録と合わないので覚えないが、その種類の知らせを送る装置だということは覚える
        await system.WorkHostLink.EquipmentSignalsTo(system.WorkLedger).ReportProcessingFinishedAsync(Aa1, W2, Token);
        Assert.Equal(new WatchedDeviceWire("AA0001", "heard", "heard", true, [], []), WatchOf(system).Devices.Single());

        // 1個めを運ぶ。降ろし終えたら、装置は加工中（仮の装置は、上位が加工を頼んだものとして、加工を始める）
        await TransferAsync(system, first, W1, "loader:LD0001", TransferSide.Load);
        await TransferAsync(system, first, W1, "device:AA0001", TransferSide.Unload);
        await CompleteAsync(system, first, C1);
        Assert.Equal(new WatchedDeviceWire("AA0001", "heard", "heard", false, ["W-1"], []), WatchOf(system).Devices.Single());
        Assert.Equal(new OnDevice(Aa1, DeviceWorkPhase.Processing), system.WorkLedger.Works().Single(w => w.Id == W1).Location);

        // 加工が終わっていないのに、装置から積む頼みが来た：受けるが、終わるまで待つ
        Assert.Equal(
            new HostRequestAccepted(HostWaitingReason.SourceNotFinished),
            await host.RequestTransportAsync(new HostWorkTransportRequest(C3, W1, WorkAcceptor.Loader(Ld1)), Token));
        Assert.Empty(system.WorkHostLink.ActiveTrips());
        Assert.Equal(["C-2", "C-3"], WatchOf(system).Waiting.Select(w => w.CommandId));

        // 仮の装置が「加工が終わった」と知らせたら、配車へ頼む（運転が停止なので、停止で待っていると報告する）
        Assert.True(
            await TestWait.EventuallyAsync(() => StatusOf(system, C3)?.Waiting == HostWaitingReason.OperationStopped),
            $"加工が終わったあとも、C-3 を配車へ頼んでいません（{StatusOf(system, C3)}）。");
        Assert.Equal(new WatchedDeviceWire("AA0001", "heard", "heard", false, [], ["W-1"]), WatchOf(system).Devices.Single());
        Assert.Equal(HostWaitingReason.DestinationNotAccepting, StatusOf(system, C2)?.Waiting); // 2個めは、まだ待つ
        Assert.Equal(new OnDevice(Aa1, DeviceWorkPhase.Processing), system.WorkLedger.Works().Single(w => w.Id == W1).Location); // 装置の知らせで、ワークの記録は変えない

        // 装置から積み終えたら、仮の装置が「受け入れできる」と知らせ、待っていた2個めを配車へ頼む
        var third = TripOf(system, W1);
        await TransferAsync(system, third, W1, "device:AA0001", TransferSide.Load);
        Assert.True(
            await TestWait.EventuallyAsync(() => StatusOf(system, C2)?.Waiting == HostWaitingReason.OperationStopped),
            $"装置が受け入れできると知らせたあとも、C-2 を配車へ頼んでいません（{StatusOf(system, C2)}）。");
        Assert.Empty(WatchOf(system).Waiting);
        Assert.Equal(new WatchedDeviceWire("AA0001", "heard", "heard", true, [], []), WatchOf(system).Devices.Single() with { PickupWaits = WatchedPickupWaitsWire.None });

        // 加工が終わってから AGV が積み終えるまでを、装置の待ち時間の実績に数える（M2d-2）
        Assert.Equal(1, WatchOf(system).Devices.Single().PickupWaits.TodayCount);
        Assert.NotNull(WatchOf(system).Devices.Single().PickupWaits.LatestSeconds);
        await TransferAsync(system, third, W1, "loader:LD0001", TransferSide.Unload);
        await CompleteAsync(system, third, C3);
        await LinkedOf(system).WhenReportsIdleAsync();

        // 報告は、起きた順に、連番どおりに届く
        Assert.True(await TestWait.EventuallyAsync(() => ProgressOf(system, C3).Count >= 6), $"C-3 の報告が {ProgressOf(system, C3).Count} 件です。");
        Assert.Equal(
            [
                new HostTransportProgressReport(C2, HostTransportProgress.Accepted),
                new HostTransportProgressReport(C2, HostTransportProgress.Waiting, HostWaitingReason.DestinationNotAccepting),
                new HostTransportProgressReport(C2, HostTransportProgress.Waiting, HostWaitingReason.OperationStopped),
            ],
            ProgressOf(system, C2));
        Assert.Equal(
            [
                new HostTransportProgressReport(C3, HostTransportProgress.Accepted),
                new HostTransportProgressReport(C3, HostTransportProgress.Waiting, HostWaitingReason.SourceNotFinished),
                new HostTransportProgressReport(C3, HostTransportProgress.Waiting, HostWaitingReason.OperationStopped),
                new HostTransportProgressReport(C3, HostTransportProgress.Loaded),
                new HostTransportProgressReport(C3, HostTransportProgress.Unloaded),
                new HostTransportProgressReport(C3, HostTransportProgress.Completed),
            ],
            ProgressOf(system, C3));
        Assert.Equal(Enumerable.Range(1, host.Received.Count).Select(i => (long)i), host.Received.Select(r => r.Sequence));

        // 待たせたわけと、運ぶことにしたわけは、ログに残す
        Assert.Contains(_logs.Entries, e => e.Message.Contains("C-2", StringComparison.Ordinal) && e.Message.Contains("待たせます", StringComparison.Ordinal) && e.Message.Contains("AA0001", StringComparison.Ordinal));
        Assert.Contains(_logs.Entries, e => e.Message.Contains("C-3", StringComparison.Ordinal) && e.Message.Contains("配車へ頼みました", StringComparison.Ordinal));
    }
}
