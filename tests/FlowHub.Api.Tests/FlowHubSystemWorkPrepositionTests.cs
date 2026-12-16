using System.Text;
using FlowHub.Api.Composition;
using FlowHub.Api.Composition.Screens;
using FlowHub.Api.Database;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Application;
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
/// 組み立てのテスト：ワークのコネクテッドの先回り（docs/domain/host-link.md「コネクテッドの中身」の「先回り」）。
/// 上位は仮の上位、装置とローダーは仮の相手、配車と交通整理は本物（AGV は AG0001 の1台。走行の完了は返さない）。
/// 現場：ローダー LD0001（パネル L。そのままで入庫、フレームで出庫）、装置 AA0001（パネル D。そのまま → フレーム）。D の手前のパネルは A。
/// </summary>
/// <remarks>
/// 装置へ運ぶ搬送（そのままのワーク。キャリア Y）は、Y を付けた AGV がいないので割り当たらず、受け渡しは、配車の「許可がほしい」を届けて代わりにする
/// （FlowHubSystemWorkConnectedTests と同じ）。装置から運ぶ搬送（フレームのワーク。キャリア X）と、先回りは、本物の AG0001 が受け持つ。
/// </remarks>
public sealed class FlowHubSystemWorkPrepositionTests : FlowHubSystemTestBase
{
    private static readonly PanelId L = new("L");
    private static readonly CarrierTypeId CarrierY = new("Y");
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Aa1 = new("AA0001");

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
        await traffic.AddAgvTypeAsync("small", new MotionProfile(500, 250, 90), Token);
        await traffic.AddAgvAsync(Agv1, "small", Token);
        var dispatching = await DispatchingDatabase.OpenAsync(b => Configure(b, DispatchingDatabase.Schema), Initialize, Token);
        await dispatching.AddAgvTypeAsync("small", goChargeBelowPercent: ChargePercent.Default, resumeAtPercent: ChargePercent.Default, Token);
        await dispatching.AddAgvAsync(Agv1, "small", CarrierX, Token);

        var panels = new HashSet<PanelId> { L, D };
        var equipment = await EquipmentDatabase.OpenAsync(b => Configure(b, EquipmentDatabase.Schema), Initialize, Token);
        var consumables = await ConsumablesDatabase.OpenAsync(b => Configure(b, ConsumablesDatabase.Schema), Initialize, equipment, Token);
        await equipment.AddAsync(new DeviceRegistration(Aa1, D, new DeviceKind("AA")), panels, Token);
        await consumables.AddDeviceAsync(new FlowHub.Consumables.Contracts.DeviceLayout(Aa1, D, []), Token);
        var works = await WorksDatabase.OpenAsync(b => Configure(b, WorksDatabase.Schema), Initialize, equipment, new IgnoringPublisher(), new FakeTimeProvider(), Token);
        Assert.Equal(WorkSettingChangeResult.Saved, await works.AddDeviceSettingAsync(new DeviceWorkSetting(Aa1, WorkForm.Bare, WorkForm.Framed, 1), Token));
        Assert.Equal(WorkSettingChangeResult.Saved, await works.AddLoaderAsync(new LoaderRegistration(Ld1, L), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), panels, Token));
        await works.SetCarrierAsync(WorkForm.Bare, CarrierY, Token); // Y を付けた AGV はいない（装置へ運ぶ搬送は、割り当たらない）
        await works.SetCarrierAsync(WorkForm.Framed, CarrierX, Token);
    }

    private sealed class IgnoringPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    /// <summary>コネクテッドで起動する（上位は仮の上位。仮の装置の加工の時間は 0.8 秒）。</summary>
    /// <param name="processingDelay">仮の装置の加工の時間。</param>
    /// <param name="timeProvider">時計（既定は、本物）。</param>
    private async Task<FlowHubSystem> StartConnectedAsync(string giveUpAfter = "00:05:00", string processingDelay = "00:00:00.800", TimeProvider? timeProvider = null)
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        configuration["HostLink:WorkMode"] = "Connected";
        configuration["HostLink:PrepositionGiveUpAfter"] = giveUpAfter;
        configuration["Simulator:DeviceTransferDelay"] = "00:00:00.050";
        configuration["Simulator:WorkProcessingDelay"] = processingDelay;
        configuration["Simulator:UseHost"] = "true";
        configuration["Traffic:AgvEndpoints:CommandWait"] = "00:00:00.300";
        _system = await FlowHubSystem.StartAsync(FlowHubSettings.Read(configuration, _directory), timeProvider ?? TimeProvider.System, _loggerFactory, Token);
        return _system;
    }

    /// <summary>進められる時計：タイマーは本物のまま、今の時刻だけを先へ飛ばせる（加工の時間の実績を、待たずに長くするため）。</summary>
    private sealed class SkippingTimeProvider : TimeProvider
    {
        private long _skippedTicks;

        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + TimeSpan.FromTicks(Interlocked.Read(ref _skippedTicks));

        public void Skip(TimeSpan time) => Interlocked.Add(ref _skippedTicks, time.Ticks);
    }

    private static WorkHostLinkPart.Linked LinkedOf(FlowHubSystem system) => Assert.IsType<WorkHostLinkPart.Linked>(system.WorkHostLink);

    private static WorkWatchSnapshot WatchOf(FlowHubSystem system) => system.WorkHostLink.Watch().ToSnapshot(1);

    private static WatchedDeviceWire DeviceOf(FlowHubSystem system) => WatchOf(system).Devices.Single();

    private static TransportId TripOf(FlowHubSystem system, WorkId work)
    {
        var number = system.WorkLedger.Works().Single(w => w.Id == work).Number;
        return system.WorkHostLink.ActiveTrips().Single(t => t.Value == number).Key;
    }

    /// <summary>配車の「許可がほしい」を届けて、AGV の走行の代わりにする。受け渡しは、仮のローダーと装置が終える。</summary>
    private static async Task TransferAsync(FlowHubSystem system, TransportId transport, WorkId work, string endpoint, TransferSide side)
    {
        var record = system.WorkLedger.Works().Single(w => w.Id == work);
        await system.Events.PublishAsync(
            new TransferPermissionRequested(EventMetadata.Start($"transport:{transport}", TimeProvider.System), transport, HostLinkTransports.WorkRequester, [record.Number.CargoRef], endpoint, side),
            Token);
        await system.AfterWorkAsync(Token);
        Assert.True(
            await TestWait.EventuallyAsync(() => system.WorkLedger.Works().Single(w => w.Id == work).Location != record.Location),
            $"ワーク {work} の受け渡し（{endpoint}、{side}）が終わりません。");
        await system.AfterWorkAsync(Token);
    }

    /// <summary>
    /// 上位の頼みで、ワークをローダーから装置 AA0001 へ運んで降ろす（加工の始まり）。搬送は、AGV に割り当たらないまま、受け渡しだけを代わりに済ませ、配車からは取りやめる。
    /// </summary>
    private static async Task UnloadAtDeviceAsync(FlowHubSystem system, WorkId work)
    {
        Assert.True(await TestWait.EventuallyAsync(() => DeviceOf(system).Accepting), "装置が、受け入れできると知らせません。");
        var command = new HostCommandId($"IN-{work.Value}");
        var answer = await LinkedOf(system).SimulatedHost.RequestTransportAsync(
            new HostWorkTransportRequest(command, work, WorkAcceptor.Device(Aa1)) { Source = HostRequestedSource.At(WorkAcceptor.Loader(Ld1)) }, Token);
        Assert.IsType<HostRequestAccepted>(answer);
        var transport = TripOf(system, work);
        await TransferAsync(system, transport, work, "loader:LD0001", TransferSide.Load);
        await TransferAsync(system, transport, work, "device:AA0001", TransferSide.Unload);
        await system.Events.PublishAsync(new TransportCompleted(EventMetadata.Start($"transport:{transport}", TimeProvider.System), transport, HostLinkTransports.WorkRequester), Token);
        await system.AfterWorkAsync(Token);
        Assert.True(await TestWait.EventuallyAsync(() => LinkedOf(system).Link.Transports().All(t => t.Command != command)), $"{command} が終わりません。");
        await system.Dispatching.CancelAsync(transport, Token); // 割り当て待ちのまま残った搬送を、片づける
        await system.AfterWorkAsync(Token);
    }

    /// <summary>加工を1回：降ろして、仮の装置が「加工が終わった」と知らせるのを待ち、上位が「外へ出た」と知らせて片づける。</summary>
    private static async Task ProcessOnceAsync(FlowHubSystem system, WorkId work)
    {
        await UnloadAtDeviceAsync(system, work);
        Assert.True(await TestWait.EventuallyAsync(() => DeviceOf(system).Finished.Contains(work.Value)), $"{work} の加工が終わりません。");
        Assert.Equal(HostTakenOutResult.Removed, await LinkedOf(system).SimulatedHost.ReportTakenOutAsync(work, Token));
        await system.AfterWorkAsync(Token);

        // 仮の装置は、AGV が積んだときにだけ「受け入れできる」と知らせるので、ここでは、装置の代わりに知らせる
        await system.WorkHostLink.EquipmentSignalsTo(system.WorkLedger).ReportDeviceAcceptingAsync(Aa1, Token);
        await system.AfterWorkAsync(Token);
    }

    /// <summary>AG0001 を、ローダーの受け渡しパネル L に置いてオートにし、充電残量を知らせて、運転をスタートにする（搬送を割り当てられる AGV にする）。</summary>
    private async Task ReadyAgvAndStartAsync(FlowHubSystem system)
    {
        var client = await ServeAsync(system);
        await system.Dispatching.ChangeControlStatusAsync(Agv1, ControlStatus.Auto, PositionReset.To(L, new Heading(0)), Token);
        var reset = (await CommandsAsync(client, -1)).Single()!;
        using var notified = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent($$"""{ "type": "positionResetCompleted", "number": {{reset["number"]}} }""", Encoding.UTF8, "application/json"),
            Token);
        using var battery = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative), new StringContent("""{ "type": "battery", "percent": 90 }""", Encoding.UTF8, "application/json"), Token);
        Assert.Equal(OperationStartResult.Accepted, await system.Dispatching.StartAsync(Token));
        await system.AfterWorkAsync(Token);
    }

    /// <summary>実績を <paramref name="runs"/> 回ためてから、AGV を用意して運転をスタートにし、次のワークを降ろす（加工の始まり）。</summary>
    private async Task<WorkId> StartNextAfterAsync(FlowHubSystem system, int runs)
    {
        for (var i = 1; i <= runs; i++)
        {
            await ProcessOnceAsync(system, new WorkId($"W-{i}"));
        }

        await ReadyAgvAndStartAsync(system);
        var next = new WorkId($"W-{runs + 1}");
        await UnloadAtDeviceAsync(system, next);
        return next;
    }

    // ログは、画面の様子より遅れて書かれることがある（実時間で動くため）。確かめるときは、書かれるのを待つ
    private bool Logged(params string[] parts) => _logs.Entries.Any(e => parts.All(part => e.Message.Contains(part, StringComparison.Ordinal)));

    [Fact]
    public async Task 実績が3回たまると4回めの加工の終わる見込みの前に配車がAGVを寄せ上位の頼みが来たらそのAGVで運ぶ()
    {
        await SeedSiteAsync();
        var system = await StartConnectedAsync();

        var w4 = await StartNextAfterAsync(system, runs: 3);

        // 見込みの時刻の前に、配車が、空の AG0001 を、装置の受け渡しパネルの手前のパネル A へ寄せる（積み込みは、まだ頼まない）
        Assert.True(await TestWait.EventuallyAsync(() => WatchOf(system).Prepositions.Count == 1), "先回りで AGV を寄せていません。");
        var preposition = WatchOf(system).Prepositions.Single();
        Assert.Equal(("AA0001", "AG0001", "W-4"), (preposition.DeviceSerialNumber, preposition.Agv, preposition.WorkId));
        Assert.Empty(system.Dispatching.ListAssignments());
        Assert.True(await TestWait.EventuallyAsync(() => system.Traffic.GetAgv(Agv1).RoutePanels[^1] == A), "A までの経路を持っていません。"); // 交通整理が、A までの経路を持った（予約できた区間だけを渡す）
        Assert.True(await TestWait.EventuallyAsync(() => Logged("AA0001", "W-4", "Planned", "真ん中の値")));
        Assert.True(await TestWait.EventuallyAsync(() => Logged("AA0001", "W-4", "Approaching", "AG0001")));
        Assert.Equal(3, _logs.Entries.Count(e => e.Message.Contains("NotPlanned", StringComparison.Ordinal) && e.Message.Contains("足りない", StringComparison.Ordinal))); // 実績が足りないあいだは、見積もらなかった

        // 加工が終わって、上位の頼みが来たら、ふつうの割り当てで、近くにいる AG0001 が選ばれる。先回りは役目を終える
        // 「加工が終わった」と、見込みを消すことは、画面の様子に別々に届くことがある（実時間で動くため）。両方そろうのを待つ
        Assert.True(
            await TestWait.EventuallyAsync(() => DeviceOf(system) is var device && device.Finished.Contains("W-4") && device.ExpectedFinishAt is null),
            "W-4 の加工が終わらないか、終わる見込みが消えません。");
        var answer = await LinkedOf(system).SimulatedHost.RequestTransportAsync(new HostWorkTransportRequest(new HostCommandId("OUT-4"), w4, WorkAcceptor.Loader(Ld1)), Token);
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.NotWaiting), answer);
        await system.AfterWorkAsync(Token);

        var assignment = Assert.Single(system.Dispatching.ListAssignments());
        Assert.Equal((Agv1, TripOf(system, w4)), (assignment.Agv, assignment.Transport));
        Assert.Empty(WatchOf(system).Prepositions);
        Assert.True(await TestWait.EventuallyAsync(() => Logged("AA0001", "W-4", "Ended", "Served")));
    }

    [Fact]
    public async Task 加工中は終わる見込みを出し見込みを決まった時間過ぎても頼みが来なければ先回りをやめる()
    {
        await SeedSiteAsync();
        var system = await StartConnectedAsync(giveUpAfter: "00:00:03");
        var before = DateTimeOffset.UtcNow;

        await StartNextAfterAsync(system, runs: 3);

        // 寄せているあいだの様子は、見つけたその場で写し取る（見つけたあとに読み直すと、そのあいだに先回りをやめていることがある。実時間で動くため）
        var seen = WatchOf(system).Prepositions.Take(0).ToList();
        Assert.True(
            await TestWait.EventuallyAsync(() =>
            {
                seen = [.. WatchOf(system).Prepositions];
                return seen.Count == 1;
            }),
            "先回りで AGV を寄せていません。");
        var expected = Assert.NotNull(seen.Single().ExpectedFinishAt);
        Assert.InRange(expected, before, DateTimeOffset.UtcNow.AddSeconds(5));

        // 上位の頼みが来ないまま、決まった時間（3 秒）を過ぎたら、配車の寄せておく頼みを取りやめる（AGV は、ふつうの空きに戻る）。
        // 数え始めは、「加工が終わった」が来ていれば終わった時刻、来ていなければ見込みの時刻（domain/host-link.md「先回り」。2026-12-15 に決定）。
        // 仮の装置は実時間で加工を終えるので、見込みより少し早く終わることがある。やめる直前に見えた様子から、数え始めを読む
        var last = seen.Single();
        Assert.True(
            await TestWait.EventuallyAsync(
                () =>
                {
                    var now = WatchOf(system).Prepositions;
                    if (now.Count == 0)
                    {
                        return true;
                    }

                    last = now.Single();
                    return false;
                },
                attempts: 300),
            "先回りをやめていません。");
        var countFrom = last.FinishedAt ?? expected;
        Assert.True(DateTimeOffset.UtcNow >= countFrom.AddSeconds(3), $"数え始め（{countFrom:HH:mm:ss.fff}）から 3 秒過ぎる前に、やめました。");
        Assert.True(await TestWait.EventuallyAsync(() => Logged("AA0001", "W-4", "Ended", "GaveUp")), "やめたわけが、ログにありません。");
        Assert.Empty(system.Dispatching.ListAssignments());
    }

    [Fact]
    public async Task 実績が3回に足りない装置は終わる見込みを出さず加工が終わった知らせをきっかけに寄せる()
    {
        await SeedSiteAsync();
        var system = await StartConnectedAsync();

        var w3 = await StartNextAfterAsync(system, runs: 2);

        // 見積もれないので、見込みは出さない。「加工が終わった」が来たら、空の AG0001 を、装置の受け渡しパネルの手前のパネル A へ寄せる
        Assert.Null(DeviceOf(system).ExpectedFinishAt);
        Assert.True(await TestWait.EventuallyAsync(() => WatchOf(system).Prepositions.Count == 1), "加工が終わったのに、AGV を寄せていません。");
        var preposition = WatchOf(system).Prepositions.Single();
        Assert.Equal(("AA0001", "AG0001", "W-3"), (preposition.DeviceSerialNumber, preposition.Agv, preposition.WorkId));
        Assert.Null(preposition.ExpectedFinishAt);
        Assert.NotNull(preposition.FinishedAt);
        Assert.Contains(w3.Value, DeviceOf(system).Finished);
        Assert.Empty(system.Dispatching.ListAssignments()); // 積み込みは、まだ頼まない
        Assert.Equal(A, system.Traffic.GetAgv(Agv1).RoutePanels[^1]);
        Assert.True(await TestWait.EventuallyAsync(() => Logged("AA0001", "W-3", "NotPlanned", "2 回")));
        Assert.True(await TestWait.EventuallyAsync(() => Logged("AA0001", "W-3", "Planned", "加工が終わった知らせ")));
        Assert.True(await TestWait.EventuallyAsync(() => Logged("AA0001", "W-3", "Approaching", "AG0001")));

        // 上位の頼みが来たら、ふつうの割り当てで、近くにいる AG0001 が選ばれる。先回りは役目を終える
        var answer = await LinkedOf(system).SimulatedHost.RequestTransportAsync(new HostWorkTransportRequest(new HostCommandId("OUT-3"), w3, WorkAcceptor.Loader(Ld1)), Token);
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.NotWaiting), answer);
        await system.AfterWorkAsync(Token);

        var assignment = Assert.Single(system.Dispatching.ListAssignments());
        Assert.Equal((Agv1, TripOf(system, w3)), (assignment.Agv, assignment.Transport));
        Assert.Empty(WatchOf(system).Prepositions);
        Assert.True(await TestWait.EventuallyAsync(() => Logged("AA0001", "W-3", "Ended", "Served")));
    }

    [Fact]
    public async Task 見込みより早く加工が終わってまだ寄せていなかったらその場で寄せる()
    {
        await SeedSiteAsync();
        var time = new SkippingTimeProvider();
        var system = await StartConnectedAsync(processingDelay: "01:00:00", timeProvider: time); // 仮の装置は「加工が終わった」を知らせない（テストが、装置の代わりに知らせる）
        var signals = system.WorkHostLink.EquipmentSignalsTo(system.WorkLedger);

        // 実績を3回ためる（どれも、10 分あまり。時計を飛ばして、待たずに済ませる）
        for (var i = 1; i <= 3; i++)
        {
            var work = new WorkId($"W-{i}");
            await UnloadAtDeviceAsync(system, work);
            time.Skip(TimeSpan.FromMinutes(10));
            await signals.ReportProcessingFinishedAsync(Aa1, work, Token);
            await system.AfterWorkAsync(Token);
            Assert.Equal(HostTakenOutResult.Removed, await LinkedOf(system).SimulatedHost.ReportTakenOutAsync(work, Token));
            await signals.ReportDeviceAcceptingAsync(Aa1, Token);
            await system.AfterWorkAsync(Token);
        }

        // 4回めの加工：見込みは 10 分あまり先なので、まだ寄せない
        await ReadyAgvAndStartAsync(system);
        var w4 = new WorkId("W-4");
        await UnloadAtDeviceAsync(system, w4);
        var expected = Assert.NotNull(DeviceOf(system).ExpectedFinishAt);
        Assert.True(expected > time.GetUtcNow().AddMinutes(9), $"見込みが近すぎます（{expected}）。");
        Assert.Empty(WatchOf(system).Prepositions);
        Assert.Empty(system.Traffic.GetAgv(Agv1).RoutePanels);

        // 見込みより早く「加工が終わった」が来た：その場で寄せる（積む頼みは、まだない）
        await signals.ReportProcessingFinishedAsync(Aa1, w4, Token);
        await system.AfterWorkAsync(Token);

        Assert.True(await TestWait.EventuallyAsync(() => WatchOf(system).Prepositions.Count == 1), "見込みより早く終わったのに、AGV を寄せていません。");
        var preposition = WatchOf(system).Prepositions.Single();
        Assert.Equal(("AA0001", "AG0001", "W-4"), (preposition.DeviceSerialNumber, preposition.Agv, preposition.WorkId));
        Assert.Null(preposition.ExpectedFinishAt);
        Assert.NotNull(preposition.FinishedAt);
        Assert.Empty(system.Dispatching.ListAssignments());
        Assert.Equal(A, system.Traffic.GetAgv(Agv1).RoutePanels[^1]);
        Assert.True(await TestWait.EventuallyAsync(() => Logged("AA0001", "W-4", "Planned", "真ん中の値")));
        Assert.True(await TestWait.EventuallyAsync(() => Logged("AA0001", "W-4", "Planned", "加工が終わった知らせ")));
        Assert.True(await TestWait.EventuallyAsync(() => Logged("AA0001", "W-4", "Approaching", "AG0001")));
    }

    [Fact]
    public async Task 加工が終わったときその装置から積む頼みがもうあれば寄せない()
    {
        await SeedSiteAsync();
        var system = await StartConnectedAsync(processingDelay: "00:00:03");

        // 1回めの加工で、装置が「加工が終わった」も送る装置だとわかる（待たせるかは、知らせの種類ごとに見る）。実績は 1回なので、見積もりでは寄せない
        var w2 = await StartNextAfterAsync(system, runs: 1);

        // 加工が終わる前に、上位が、その装置から積む頼みを出した（終わるまで待たせる）
        var answer = await LinkedOf(system).SimulatedHost.RequestTransportAsync(new HostWorkTransportRequest(new HostCommandId("OUT-AGAIN"), w2, WorkAcceptor.Loader(Ld1)), Token);
        Assert.Equal(new HostRequestAccepted(HostWaitingReason.SourceNotFinished), answer);

        // 加工が終わったら、待たせていた頼みを配車へ頼む。積む頼みがもうあるので、先回りでは寄せない
        Assert.True(await TestWait.EventuallyAsync(() => system.Dispatching.ListAssignments().Count == 1), "待たせていた頼みが、割り当たりません。");
        await system.AfterWorkAsync(Token);
        Assert.Empty(WatchOf(system).Prepositions);
        Assert.True(await TestWait.EventuallyAsync(() => Logged("AA0001", "W-2", "NotPlanned", "積む頼みがもうある")));
        Assert.DoesNotContain(_logs.Entries, e => e.Message.Contains("Approaching", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 寄せたAGVにほかの搬送が来たらそちらに割り当てる()
    {
        await SeedSiteAsync();
        var system = await StartConnectedAsync();
        await StartNextAfterAsync(system, runs: 3);
        Assert.True(await TestWait.EventuallyAsync(() => WatchOf(system).Prepositions.Count == 1), "先回りで AGV を寄せていません。");

        // ほかの頼み手の搬送（ローダーから運ぶ。キャリア X）が来た：寄せている AG0001 を、そちらに使う
        var other = await system.Dispatching.RequestTransportAsync(
            new TransportOrder("test", ["C-1"], L, "loader:LD0001", D, "device:AA0001", CarrierX, TransportPriority.Unranked, DateTimeOffset.MaxValue), Token);
        await system.AfterWorkAsync(Token);

        var assignment = Assert.Single(system.Dispatching.ListAssignments());
        Assert.Equal((Agv1, other), (assignment.Agv, assignment.Transport));
        Assert.True(await TestWait.EventuallyAsync(() => WatchOf(system).Prepositions.Count == 0), "搬送に譲った AGV を、まだ先回りで寄せていることになっています。");
        Assert.True(await TestWait.EventuallyAsync(() => Logged("AA0001", "W-4", "Waiting", "搬送が割り当てられました")));
    }
}
