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
using FlowHub.Gateway.HostSystem;
using FlowHub.HostLink.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Simulator;
using FlowHub.Traffic;
using FlowHub.Traffic.Infrastructure;
using FlowHub.Works.Contracts;
using FlowHub.Works.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Api.Tests;

/// <summary>
/// 組み立てのテスト：ワークのインテグレーテッドで、上位とつなぐ（docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）。
/// ワークの搬送計画は今までどおり組み込み、セルとしての窓口を組み込む。上位は、入庫の指定（レシピ・サイズ・優先度）を出し、このシステムは、1台の装置として報告する。
/// 現場：ローダー LD0001（パネル L。そのままで入庫、フレームで出庫）、装置 AA0001（パネル D。そのまま → フレーム）、レシピ R1（AA0001 だけ）、サイズ 12インチ。
/// 入庫の指定をするもとは「上位」。AGV は登録していない（搬送は、頼まれても割り当たらない）。
/// </summary>
public sealed class FlowHubSystemWorkCellTests : FlowHubSystemTestBase
{
    private static readonly PanelId L = new("L");
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Aa1 = new("AA0001");
    private static readonly WorkId W1 = new("W-1");
    private static readonly WorkId W2 = new("W-2");
    private static readonly RecipeId R1 = new("R1");
    private static readonly WorkSizeId Size12 = new("12インチ");
    private static readonly HostCommandId D1 = new("D-1");
    private static readonly HostDesignationAccepted AppliedNow = new(HostDesignationState.Designated);

    private static HostDesignationRequest Designation(HostCommandId command, WorkId work) => new(command, work, R1, Size12, WorkPriority.None);

    /// <summary>マップ、装置とローダーとそのワークの設定、キャリアの種類、レシピ、サイズ、入庫の指定をするもとを DB に入れる。</summary>
    private async Task SeedSiteAsync(DesignationSource source = DesignationSource.Upstream)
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
        Assert.Equal(WorkSettingChangeResult.Saved, await works.AddSizeAsync(Size12, Token));
        Assert.Empty((await works.AddRecipeAsync(new Recipe(R1, [new RecipeStep([new RecipeStepDevice(Aa1, new DeviceDataName("d-1"))])]), Token)).Problems);
        Assert.Equal(WorkSettingChangeResult.Saved, await works.SetDesignationSourceAsync(source, Token));
    }

    private sealed class IgnoringPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    /// <summary>インテグレーテッドで起動する。<paramref name="workHost"/> が null なら、上位とつなぐかを書かない（スタンドアロン）。</summary>
    private async Task<FlowHubSystem> StartAsync(string? workHost = "Linked", Action<ConfigurationManager>? configure = null)
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        configuration["HostLink:WorkHost"] = workHost;
        configuration["Simulator:WorkEntryInterval"] = "00:00:00"; // 仮のローダーは、間隔ごとの「入庫した」を出さない（テストが入庫させる）
        configuration["Simulator:DeviceTransferDelay"] = "00:00:00.050";
        configuration["Simulator:UseHost"] = "true"; // 上位の代わりに、仮の上位が報告を受ける（上位の URL とキーは要らない）
        configure?.Invoke(configuration);
        _system = await FlowHubSystem.StartAsync(FlowHubSettings.Read(configuration, _directory), TimeProvider.System, _loggerFactory, Token);
        return _system;
    }

    private static WorkHostLinkPart.CellLinked CellOf(FlowHubSystem system) => Assert.IsType<WorkHostLinkPart.CellLinked>(system.WorkHostLink);

    private static HostSimulator HostOf(FlowHubSystem system) => CellOf(system).SimulatedHost;

    /// <summary>ローダーの「入庫した」を、仮のローダーと同じ口から届ける。</summary>
    private static async Task EnterAsync(FlowHubSystem system, WorkId work)
    {
        Assert.IsType<WorkEntered>(await system.WorkHostLink.EquipmentSignalsTo(system.WorkLedger).ReportEnteredAsync(Ld1, ReadWorkId.Of(work), Token));
        await SettleAsync(system);
    }

    /// <summary>仮の上位に届いた報告の中身（届いた順）。裏で送るので、その件数が届くまで待つ。</summary>
    private static async Task<IReadOnlyList<HostReportContent>> DeliveredAsync(FlowHubSystem system, int count)
    {
        var host = HostOf(system);
        Assert.True(await TestWait.EventuallyAsync(() => host.Received.Count >= count), $"上位に届いた報告が {host.Received.Count} 件です（{count} 件を待っていました）。");
        return [.. host.Received.Select(r => r.Content)];
    }

    private static WorkStage StageOf(FlowHubSystem system, WorkId work) => system.WorkLedger.Works().Single(w => w.Id == work).Stage;

    [Fact]
    public async Task インテグレーテッドで上位とつなぐとワークの搬送計画を組み込んだままセルとしての窓口を組み込んで起動する()
    {
        await SeedSiteAsync();

        var system = await StartAsync();

        Assert.IsType<WorkPlanningPart.BuiltIn>(system.WorkPlanning); // 何をどこへ運ぶかは、このシステムが決めるまま
        Assert.IsType<WorkHostLinkPart.CellLinked>(system.WorkHostLink);
        Assert.True(File.Exists(Path.Combine(_directory, "hostlink.db")));
        Assert.Equal(2, system.WorkLedger.Acceptances().Count); // 装置とローダーの知らせは、今までどおり、ワークの記録が受ける
        Assert.True(system.WorkHostLink.HostRoleOnScreen); // レシピの登録などの画面の操作は、今までどおり
        Assert.Equal(
            new HostLinkStatus("integrated", "integrated", "connected") { WorkHost = "linked", StoppedBy = "screen", WorkCellLinked = true, SendsReports = true }, // 起動のときの停止は、人が止めたものとして扱う
            system.ReadHostLink().ToStatus());
    }

    [Fact]
    public async Task 上位とつなぐのに上位のURLとキーがないときと読めない値のときは起動を止める()
    {
        await SeedSiteAsync();

        var noUrl = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(configure: c => c["Simulator:UseHost"] = "false"));
        var unreadable = await Assert.ThrowsAsync<InvalidOperationException>(() => StartAsync(workHost: "つなぐ"));

        Assert.StartsWith(HostConnectionCheck.Stopped, noUrl.Message, StringComparison.Ordinal);
        Assert.Contains("HostLink:HostUrl", noUrl.Message, StringComparison.Ordinal);
        Assert.Contains("HostLink:ApiKey", noUrl.Message, StringComparison.Ordinal);
        Assert.StartsWith(WorkHostCheck.Stopped, unreadable.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 入庫したワークを上位へ報告し上位の指定を当てて入庫の前の指定は入庫したら当てる()
    {
        await SeedSiteAsync();
        var system = await StartAsync();

        // 入庫したのに指定がない：報告して待つ
        await EnterAsync(system, W1);
        Assert.IsType<AwaitingDesignation>(StageOf(system, W1));

        // 上位が指定する：その場で当てる。入庫の前の指定は、覚える
        Assert.Equal(AppliedNow, await HostOf(system).DesignateAsync(Designation(D1, W1), Token));
        Assert.Equal(new HostDesignationAccepted(HostDesignationState.AwaitingEntry), await HostOf(system).DesignateAsync(Designation(new HostCommandId("D-2"), W2), Token));
        Assert.IsType<WorkDesignated>(StageOf(system, W1));
        Assert.Equal(W2, Assert.Single(CellOf(system).Link.PendingDesignations()).Work);

        // 入庫したら、覚えていた指定が当たる
        await EnterAsync(system, W2);
        Assert.IsType<WorkDesignated>(StageOf(system, W2));

        Assert.Equal(
            [
                StoppedOnLaunch,
                new HostWorkEnteredReport(W1, Ld1, HostEntryDesignation.AwaitingDesignation),
                new HostWorkDesignatedReport(W1, R1, HostDesignator.Host),
                new HostWorkEnteredReport(W2, Ld1, HostEntryDesignation.Designated),
                new HostWorkDesignatedReport(W2, R1, HostDesignator.Host),
            ],
            await DeliveredAsync(system, 5));
        Assert.Contains(_logs.Entries, entry => entry.Message.Contains("セルとしての窓口の判断", StringComparison.Ordinal) && entry.Message.Contains("D-1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task セルとしての窓口はキーで守って受け搬送の頼みの窓口は連携していないと断る()
    {
        await SeedSiteAsync();
        var system = await StartAsync(configure: c => c["HostLink:ApiKey"] = "cell-key");
        var client = await ServeAsync(system);
        client.DefaultRequestHeaders.Add(HostEndpoints.KeyHeader, "cell-key");
        await EnterAsync(system, W1);

        var designated = await PostJsonAsync(client, "/host/cell/designations", """{ "commandId": "D-1", "workId": "W-1", "recipe": "R1", "size": "12インチ", "priority": 2 }""");
        var remembered = await PostJsonAsync(client, "/host/cell/designations", """{ "commandId": "D-2", "workId": "W-2", "recipe": "R1", "size": "12インチ" }""");
        var status = await GetJsonAsync(client, "/host/cell/status");
        var works = await GetJsonAsync(client, "/host/cell/works");
        using var transport = await client.PostAsync(
            new Uri("/host/works/transports", UriKind.Relative),
            new StringContent("""{ "commandId": "C-1", "workId": "W-1", "destination": { "kind": "device", "serialNumber": "AA0001" } }""", System.Text.Encoding.UTF8, "application/json"),
            Token);
        using var anonymous = new HttpClient { BaseAddress = client.BaseAddress };
        using var noKey = await anonymous.GetAsync(new Uri("/host/cell/status", UriKind.Relative), Token);

        Assert.Equal("""{"result":"accepted","state":"designated"}""", designated.ToJsonString());
        Assert.Equal("""{"operation":"stopped","stoppedBy":"screen"}""", status.ToJsonString());
        Assert.Equal("W-1", works["works"]![0]!["workId"]!.GetValue<string>());
        Assert.Equal(("waitingForTransport", "R1", 2), (works["works"]![0]!["state"]!.GetValue<string>(), works["works"]![0]!["recipe"]!.GetValue<string>(), works["works"]![0]!["priority"]!.GetValue<int>()));
        Assert.Equal("""{"result":"accepted","state":"awaitingEntry"}""", remembered.ToJsonString());
        var pending = Assert.Single(works["pendingDesignations"]!.AsArray())!; // 入庫の前に覚えた指定は、上位の問い合わせで見える
        Assert.Equal(("D-2", "W-2", "R1", "12インチ"), (pending["commandId"]!.GetValue<string>(), pending["workId"]!.GetValue<string>(), pending["recipe"]!.GetValue<string>(), pending["size"]!.GetValue<string>()));
        Assert.Equal(HttpStatusCode.Conflict, transport.StatusCode);
        Assert.Equal("""{"result":"refused","reason":"notLinked"}""", await transport.Content.ReadAsStringAsync(Token));
        Assert.Equal(HttpStatusCode.Unauthorized, noKey.StatusCode);
    }

    [Fact]
    public async Task 上位が指定する現場では上位との通信が切れているあいだだけ画面で指定でき指定したことをつながったら上位へ報告する()
    {
        await SeedSiteAsync();
        var system = await StartAsync(configure: c => c["HostLink:ReportRetryAfter"] = "00:00:00.200"); // 届かなかった報告を、すぐ送り直す
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        await EnterAsync(system, W1);
        Assert.Equal([StoppedOnLaunch, new HostWorkEnteredReport(W1, Ld1, HostEntryDesignation.AwaitingDesignation)], await DeliveredAsync(system, 2));

        // つながっている：画面に「指定する」を出さず、頼まれても断る
        Assert.Equal("byHost", WorksSnapshot.From(1, system.ReadWorks()).ScreenDesignation);
        Assert.Equal((HttpStatusCode.OK, "hostRole"), await OperateAsync(client, "/works/W-1/designate", """{ "recipe": "R1", "size": "12インチ" }"""));
        Assert.IsType<AwaitingDesignation>(StageOf(system, W1));

        // 上位との通信が切れた（報告が届かない）：画面で指定できる
        HostOf(system).Fail = true;
        await EnterAsync(system, W2);
        Assert.True(await TestWait.EventuallyAsync(() => system.ReadHostLink().ToStatus().HostConnection == "disconnected"), "上位との通信が、切れたことになりません。");
        Assert.Equal("standingIn", WorksSnapshot.From(1, system.ReadWorks()).ScreenDesignation);
        Assert.Equal((HttpStatusCode.OK, "designated"), await OperateAsync(client, "/works/W-1/designate", """{ "recipe": "R1", "size": "12インチ" }"""));
        Assert.IsType<WorkDesignated>(StageOf(system, W1));
        Assert.Equal(2, HostOf(system).Received.Count); // 切れているあいだは、届かない（帳面にたまる）

        // つながったら、ためた報告が、順に届く（画面で指定したことも）
        HostOf(system).Fail = false;
        Assert.Equal(
            [
                StoppedOnLaunch,
                new HostWorkEnteredReport(W1, Ld1, HostEntryDesignation.AwaitingDesignation),
                new HostWorkEnteredReport(W2, Ld1, HostEntryDesignation.AwaitingDesignation),
                new HostWorkDesignatedReport(W1, R1, HostDesignator.Screen),
            ],
            await DeliveredAsync(system, 4));
    }

    [Fact]
    public async Task 上位が止まったまま起動すると確かめの間隔を待たずに切れているになり画面で指定できる()
    {
        await SeedSiteAsync();
        await using var receiver = await HostReceiver.StartAsync();
        receiver.Status = 503;
        var system = await StartAsync(configure: c =>
        {
            c["Simulator:UseHost"] = "false"; // 本物の上位の URL へ送る（止まっている上位の代わり）
            c["HostLink:HostUrl"] = receiver.Url;
            c["HostLink:ApiKey"] = "cell-key";
        });
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        // 確かめの間隔（既定 30秒）より、ずっと短いあいだに、切れているになる（報告は、起動したときの停止のほかは、まだ何も足していない）
        Assert.True(await TestWait.EventuallyAsync(() => system.ReadHostLink().ToStatus().HostConnection == "disconnected"), "上位との通信が、切れているになりません。");

        // 上位が指定する現場でも、切れているので、画面で指定できる
        await EnterAsync(system, W1);
        Assert.Equal("standingIn", WorksSnapshot.From(1, system.ReadWorks()).ScreenDesignation);
        Assert.Equal((HttpStatusCode.OK, "designated"), await OperateAsync(client, "/works/W-1/designate", """{ "recipe": "R1", "size": "12インチ" }"""));
        Assert.IsType<WorkDesignated>(StageOf(system, W1));
    }

    [Fact]
    public async Task 起動したときの停止を全体の状態として最初に上位へ報告し人が止めたものとして扱う()
    {
        await SeedSiteAsync();

        var system = await StartAsync();

        Assert.Equal([new HostOperationReport(HostOperationState.Stopped)], await DeliveredAsync(system, 1));
        Assert.Equal(HostOperationHold.StoppedByPerson, CellOf(system).OperationHold(running: false));
    }

    [Fact]
    public async Task 上位が止めたものは上位からスタートでき人が画面で止めたものは上位からはスタートできない()
    {
        await SeedSiteAsync();
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        var host = HostOf(system);

        // 起動のときの停止は、人が止めたものとして扱う：上位からは、スタートできない
        Assert.Equal(HostStartResult.StoppedByPerson, await host.StartOperationAsync(Token));
        Assert.False(system.Dispatching.IsRunning);

        // 人が画面でスタートし、上位が止める：だれが止めたかを画面へ出す。上位からスタートできる
        using var started = await client.PostAsync(new Uri("/system/start", UriKind.Relative), null, Token);
        Assert.Equal(HttpStatusCode.OK, started.StatusCode); // スタートは 200 と started（2026-12-21）
        await SettleAsync(system); // 画面の操作は、続きの処理（配車のスタートの知らせを届ける）を待たずに返るので、届け終えるのを待つ
        Assert.Equal("none", system.ReadHostLink().ToStatus().StoppedBy);
        await host.StopOperationAsync(Token);
        Assert.False(system.Dispatching.IsRunning);
        Assert.Equal("host", system.ReadHostLink().ToStatus().StoppedBy);
        Assert.Equal(HostStartResult.Accepted, await host.StartOperationAsync(Token));
        Assert.True(system.Dispatching.IsRunning);

        // 人が画面で止める：上位からは、スタートできない
        using var stopped = await client.PostAsync(new Uri("/system/stop", UriKind.Relative), null, Token);
        Assert.Equal(HttpStatusCode.NoContent, stopped.StatusCode);
        Assert.Equal("screen", system.ReadHostLink().ToStatus().StoppedBy);
        Assert.Equal(HostStartResult.StoppedByPerson, await host.StartOperationAsync(Token));
        Assert.False(system.Dispatching.IsRunning);

        Assert.Equal(
            [
                StoppedOnLaunch,
                new HostOperationReport(HostOperationState.Started),
                new HostOperationReport(HostOperationState.Stopped),
                new HostOperationReport(HostOperationState.Started),
                new HostOperationReport(HostOperationState.Stopped),
            ],
            await DeliveredAsync(system, 5));
    }

    [Fact]
    public async Task 上位とつながない設定で入庫の指定をするもとが上位なら起動のときに知らせて画面で指定できる()
    {
        await SeedSiteAsync();

        var system = await StartAsync(workHost: null);
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        // 起動は止めない。設定の誤りとして、ログと画面で知らせる
        Assert.IsType<WorkHostLinkPart.NotLinked>(system.WorkHostLink);
        Assert.Contains(system.Notices.Recent, notice => notice.Detail == FlowHubSystem.DesignationSourceWithoutHost);
        Assert.Contains(_logs.Entries, entry => entry.Message.Contains("HostLink:WorkHost", StringComparison.Ordinal));
        Assert.Equal(new HostLinkStatus("integrated", "integrated", "notLinked"), system.ReadHostLink().ToStatus()); // だれが止めたかは、上位とつなぐときだけ送る

        // 画面で指定できる（だれも指定できなくならないように）
        await EnterAsync(system, W1);
        var works = WorksSnapshot.From(1, system.ReadWorks());
        Assert.Equal(("upstream", "standingIn"), (works.DesignationSource, works.ScreenDesignation));
        Assert.Equal((HttpStatusCode.OK, "designated"), await OperateAsync(client, "/works/W-1/designate", """{ "recipe": "R1", "size": "12インチ" }"""));
        Assert.IsType<WorkDesignated>(StageOf(system, W1));

        // 設定の画面では、「上位」を選べない（今の設定は「上位」のまま見せる）。「画面」には直せる
        var configuration = ConfigurationSnapshot.From(1, system.ReadScreenConfiguration());
        Assert.Equal(("upstream", "noHostLink"), (configuration.WorkDesignationSource, configuration.UpstreamDesignation));
        Assert.Equal((HttpStatusCode.OK, "noHostLink"), await OperateAsync(client, "/configuration/work-designation-source", """{ "source": "upstream" }"""));
        Assert.Equal((HttpStatusCode.OK, "saved"), await OperateAsync(client, "/configuration/work-designation-source", """{ "source": "screen" }"""));
        Assert.Equal(DesignationSource.Screen, system.WorkSettings.DesignationSource());
    }

    [Fact]
    public async Task 上位とつなぐ設定では入庫の指定をするもとを上位にも画面にも変えられる()
    {
        await SeedSiteAsync(DesignationSource.Screen);
        var system = await StartAsync();
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));

        Assert.Equal("selectable", ConfigurationSnapshot.From(1, system.ReadScreenConfiguration()).UpstreamDesignation);
        Assert.Equal((HttpStatusCode.OK, "saved"), await OperateAsync(client, "/configuration/work-designation-source", """{ "source": "upstream" }"""));
        Assert.Equal(DesignationSource.Upstream, system.WorkSettings.DesignationSource());
    }

    [Fact]
    public async Task 上位とつながない設定で入庫の指定をするもとが画面なら何も知らせず今までどおり画面で指定する()
    {
        await SeedSiteAsync(DesignationSource.Screen);

        var system = await StartAsync(workHost: "None");
        var client = await ServeSignedInScreenAsync(system);
        client.DefaultRequestHeaders.Add("X-FlowHub-CSRF", await FormToken("/identity/user/session"));
        using var cell = await client.GetAsync(new Uri("/host/cell/status", UriKind.Relative), Token);

        Assert.DoesNotContain(system.Notices.Recent, notice => notice.Detail == FlowHubSystem.DesignationSourceWithoutHost);
        Assert.True(File.Exists(Path.Combine(_directory, "hostlink.db"))); // 上位との連携の DB は、モードの印のために、どのモードでも開く（2026-12-19。窓口は組み込まない）
        Assert.Equal(HttpStatusCode.Unauthorized, cell.StatusCode); // キーを設定していないので、上位からの窓口は、すべて断る
        await EnterAsync(system, W1);
        Assert.Equal("onScreen", WorksSnapshot.From(1, system.ReadWorks()).ScreenDesignation);
        Assert.Equal((HttpStatusCode.OK, "designated"), await OperateAsync(client, "/works/W-1/designate", """{ "recipe": "R1", "size": "12インチ" }"""));
    }
}
