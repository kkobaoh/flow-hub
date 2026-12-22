using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Equipment.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// プレートの要る置き場所と、ステーションへのプレートの頼みのテスト（docs/domain/consumables.md「ステーション」「装置のストッカー」）。
/// </summary>
public class ConsumablesPlateRequestTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Near = new("S1");
    private static readonly StationSerialNumber Far = new("S2");
    private static readonly ProcessTypeId Cut = new("カット");
    private static readonly PlateTypeId Plate = new("PL");
    private static readonly VarietyId DicingBladeA = new("DA");
    private static readonly VarietyId DicingBladeB = new("DB");
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed record Fixture(ConsumablesService Service, RecordingStations Stations, RecordingUpstream Upstream, RecordingPublisher Events, FakeTimeProvider Time);

    /// <summary>装置 D1（置き場所2枚）。ステーション S1 と S2 はダイシングブレードを扱う。ダイシングブレードは PL（5個載る）。品種 DA と DB はダイシングブレード。</summary>
    private static Fixture Setup()
    {
        var time = new FakeTimeProvider(T0);
        var stations = new RecordingStations();
        var upstream = new RecordingUpstream();
        var events = new RecordingPublisher();
        var service = ConsumablesFixture.Create(stations: stations, upstream: upstream, publisher: events, time: time);
        return Setup(service, time, stations, upstream, events);
    }

    /// <summary>渡した窓口に、<see cref="Setup()"/> と同じ構成を登録する。</summary>
    private static Fixture Setup(ConsumablesService service, FakeTimeProvider time, RecordingStations? stations = null, RecordingUpstream? upstream = null, RecordingPublisher? events = null)
    {
        stations ??= new RecordingStations();
        upstream ??= new RecordingUpstream();
        events ??= new RecordingPublisher();
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), [], PlatePlaces: 2));
        service.RegisterStation(new StationLayout(Near, new PanelId("P1"), [ConsumableKind.DicingBlade]));
        service.RegisterStation(new StationLayout(Far, new PanelId("P2"), [ConsumableKind.DicingBlade]));
        service.RegisterProcessType(Cut);
        service.RegisterPlateType(new PlateTypeSettings(Plate, 5));
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, Cut, new PlateCarriage(Plate)));
        service.RegisterVariety(DicingBladeA, ConsumableKind.DicingBlade);
        service.RegisterVariety(DicingBladeB, ConsumableKind.DicingBlade);
        return new Fixture(service, stations, upstream, events, time);
    }

    private static void Stock(Fixture f, StationSerialNumber station, VarietyId variety, params string[] ids)
    {
        foreach (var id in ids)
        {
            f.Service.RegisterConsumable(new ConsumableId(id), variety, ConsumableKind.DicingBlade, ConsumableCondition.New, new AtStation(station));
        }
    }

    private static Task<StockerSettingResult> SetAsync(Fixture f, params (int Place, VarietyId Variety, int Count)[] rows) =>
        f.Service.SetStockerSettingAsync(
            Device,
            new Dictionary<VarietyId, int>(),
            new Dictionary<VarietyId, DevicePriority>(),
            rows.GroupBy(r => r.Place).ToDictionary(g => g.Key, g => new PlatePlaceSetting(g.ToDictionary(r => r.Variety, r => r.Count))),
            None);

    private static PlateNeed Need(Fixture f, int place) => f.Service.PlateNeeds().Single(n => n.Place == place);

    [Fact]
    public async Task 設定した空いている置き場所がプレートの要るところになり必要時刻は設定した時刻()
    {
        var f = Setup();
        f.Time.Advance(TimeSpan.FromMinutes(3));

        await SetAsync(f, (1, DicingBladeB, 2), (1, DicingBladeA, 1), (2, DicingBladeA, 0));

        var need = Assert.Single(f.Service.PlateNeeds()); // 置き場所2は 0 個なので要らない
        Assert.Equal(
            new PlateNeed(Device, 1, ConsumableKind.DicingBlade, Plate, [new PlaceCount(DicingBladeA, 1), new PlaceCount(DicingBladeB, 2)], [], DevicePriority.Unranked, T0.AddMinutes(3)),
            need);
    }

    [Fact]
    public async Task 品種と個数と空のプレートがそろうステーションだけが候補になる()
    {
        var f = Setup();
        Stock(f, Near, DicingBladeA, "A-1");
        Stock(f, Far, DicingBladeA, "A-2", "A-3");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await f.Service.ReportEmptyPlatesAsync(Far, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 2));

        var candidates = f.Service.PlateStationCandidates(Need(f, 1));

        Assert.Equal([Far], candidates.Select(c => c.Station));
    }

    [Fact]
    public async Task 頼むとステーションに頼みその置き場所は要るところから外れ在庫と空のプレートを取っておく()
    {
        var f = Setup();
        Stock(f, Near, DicingBladeA, "A-1", "A-2");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 2), (2, DicingBladeA, 2));

        var requested = await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None);

        var order = Assert.Single(Assert.Single(f.Stations.Requests).Orders);
        Assert.Equal(new PlateOrder(Assert.Single(requested), Device, 1, Plate, [new PlaceCount(DicingBladeA, 2)], []), order);
        Assert.Equal([2], f.Service.PlateNeeds().Select(n => n.Place));
        Assert.Empty(f.Service.PlateStationCandidates(Need(f, 2))); // A-1、A-2 と空のプレートは頼んだぶんで取ってある
    }

    [Fact]
    public async Task 頼む通信が失敗しても頼んだものとして扱う()
    {
        var f = Setup();
        Stock(f, Near, DicingBladeA, "A-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 1));
        f.Stations.FailPlates = true;

        await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None);

        Assert.Empty(f.Service.PlateNeeds());
    }

    [Fact]
    public async Task 作れないと応答したら頼みを消しそのステーションには在庫か空のプレートが増えるまで頼まない()
    {
        var f = Setup();
        Stock(f, Near, DicingBladeA, "A-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 1));
        var id = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None));

        await f.Service.ReportPlateAnswerAsync(id, PlateAnswer.CannotMake, None);

        Assert.Empty(f.Service.PlateStationCandidates(Need(f, 1)));
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 2, ReportNumbers.Next(), None);
        Assert.Equal([Near], f.Service.PlateStationCandidates(Need(f, 1)).Select(c => c.Station));
    }

    /// <summary>S1 に A-1 と空のプレート1枚を置き、置き場所1のプレートを S1 に頼んで、作れないと応答させる（S1 は候補から外れる）。</summary>
    private static async Task<Fixture> RefusedAtNearAsync()
    {
        var f = Setup();
        Stock(f, Near, DicingBladeA, "A-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 1));
        var id = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None));
        await f.Service.ReportPlateAnswerAsync(id, PlateAnswer.CannotMake, None);
        Assert.Empty(f.Service.PlateStationCandidates(Need(f, 1)));
        return f;
    }

    [Fact]
    public async Task 作れないと応答したステーションに記録のある消耗品を読み取ったらまた頼める()
    {
        var f = await RefusedAtNearAsync();
        Stock(f, Far, DicingBladeA, "A-9");

        await f.Service.ReportReadAtStationAsync(Near, new ConsumableId("A-9"), None);

        Assert.Equal([Near], f.Service.PlateStationCandidates(Need(f, 1)).Select(c => c.Station));
    }

    [Fact]
    public async Task 作れないと応答したステーションで要確認の消耗品を直したらまた頼める()
    {
        var f = Setup();
        Stock(f, Near, DicingBladeA, "A-1");
        await f.Service.ReportReadAtStationAsync(Near, new ConsumableId("U-1"), None); // 未登録の ID として入る（要確認）
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 1));
        var id = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None));
        await f.Service.ReportPlateAnswerAsync(id, PlateAnswer.CannotMake, None);
        Assert.Empty(f.Service.PlateStationCandidates(Need(f, 1)));

        await f.Service.CorrectAtStationAsync(new ConsumableId("U-1"), DicingBladeA, ConsumableCondition.New, new OperatorName("tester"), None);

        Assert.Equal([Near], f.Service.PlateStationCandidates(Need(f, 1)).Select(c => c.Station));
    }

    [Fact]
    public async Task 作れないと応答したステーションに手入力で消耗品を登録したらまた頼める()
    {
        var f = await RefusedAtNearAsync();

        await f.Service.RegisterManuallyAsync(new ConsumableId("A-9"), DicingBladeA, ConsumableCondition.New, new AtStation(Near), new OperatorName("tester"), None);

        Assert.Equal([Near], f.Service.PlateStationCandidates(Need(f, 1)).Select(c => c.Station));
    }

    [Fact]
    public async Task 作れないと応答したステーションへ手入力で消耗品を直したらまた頼める()
    {
        var f = await RefusedAtNearAsync();
        Stock(f, Far, DicingBladeA, "A-9");

        await f.Service.EditManuallyAsync(new ConsumableId("A-9"), DicingBladeA, ConsumableCondition.New, new AtStation(Near), new OperatorName("tester"), None);

        Assert.Equal([Near], f.Service.PlateStationCandidates(Need(f, 1)).Select(c => c.Station));
    }

    [Fact]
    public async Task 作れないと応答したステーションで消耗品を降ろし終えたらまた頼める()
    {
        var f = await RefusedAtNearAsync();
        var transport = new TransportId(50);
        var carried = new ConsumableId("A-9");
        f.Service.RegisterConsumable(carried, DicingBladeA, ConsumableKind.DicingBlade, ConsumableCondition.New, new OnAgv(transport));
        await f.Service.OnTransferPermissionRequestedAsync(
            new TransferPermissionRequested(EventMetadata.CreateRoot("test", f.Time), transport, ConsumablesService.Requester, [carried.Value], Endpoints.Station(Near), TransferSide.Unload), None);

        await f.Service.ReportTransferCompletedAsync(transport, [carried], None);

        Assert.Equal([Near], f.Service.PlateStationCandidates(Need(f, 1)).Select(c => c.Station));
    }

    [Fact]
    public async Task 応答もできた知らせもなく5分たったら1回だけ知らせ作れると応答があれば知らせない()
    {
        var f = Setup();
        Stock(f, Near, DicingBladeA, "A-1", "A-2");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 2, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 1), (2, DicingBladeA, 1));
        var first = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None));
        var second = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 2)], None));
        await f.Service.ReportPlateAnswerAsync(second, PlateAnswer.CanMake, None);

        f.Time.Advance(TimeSpan.FromMinutes(5));
        f.Time.Advance(TimeSpan.FromMinutes(5));

        var unanswered = Assert.Single(f.Events.Published.OfType<PlateRequestUnanswered>());
        Assert.Equal((first, Near, Device, 1), (unanswered.Request, unanswered.Station, unanswered.Device, unanswered.Place));
    }

    [Fact]
    public async Task 応答待ちの時間が過ぎて知らせたら後始末を呼ぶ()
    {
        var f = Setup();
        var afterWork = 0;
        f.Service.AttachAfterBackgroundWork(_ =>
        {
            afterWork++;
            return Task.CompletedTask;
        });
        Stock(f, Near, DicingBladeA, "A-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 1));
        await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None);

        f.Time.Advance(TimeSpan.FromMinutes(5));
        await f.Service.WhenTimersIdleAsync();

        Assert.Single(f.Events.Published.OfType<PlateRequestUnanswered>());
        Assert.Equal(1, afterWork);
    }

    [Fact]
    public async Task 応答待ちのタイマーの処理が失敗したら失敗を知らせる口へ渡し後始末を呼ぶ()
    {
        var time = new FakeTimeProvider(T0);
        var service = ConsumablesFixture.Create(publisher: new FailingPublisher<PlateRequestUnanswered>(), time: time);
        var f = Setup(service, time);
        var failures = new List<(string Work, Exception Exception)>();
        var afterWork = 0;
        service.AttachTimerFailures((work, exception) =>
        {
            failures.Add((work, exception));
            return Task.CompletedTask;
        });
        service.AttachAfterBackgroundWork(_ =>
        {
            afterWork++;
            return Task.CompletedTask;
        });
        Stock(f, Near, DicingBladeA, "A-1");
        await service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 1));
        var id = Assert.Single(await service.RequestPlatesAsync(Near, [Need(f, 1)], None));

        time.Advance(TimeSpan.FromMinutes(5));
        await service.WhenTimersIdleAsync();

        var failure = Assert.Single(failures);
        Assert.Contains($"plate:{id}", failure.Work, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(failure.Exception);
        Assert.Equal(1, afterWork);
    }

    [Fact]
    public async Task できた知らせのIDを在庫から外し頼んだ中身と合わなければ知らせる()
    {
        var f = Setup();
        Stock(f, Near, DicingBladeA, "A-1", "A-2");
        Stock(f, Near, DicingBladeB, "B-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 2));
        var id = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None));

        await f.Service.ReportPlateMadeAsync(id, [new ConsumableId("A-1"), new ConsumableId("B-1")], None);

        Assert.Equal([new StationStock(new ConsumableId("A-2"), Near)], f.Service.GetStationStock(DicingBladeA));
        Assert.Empty(f.Service.GetStationStock(DicingBladeB));
        var mismatch = Assert.Single(f.Events.Published.OfType<PlateContentsMismatched>());
        Assert.Equal([new ConsumableId("A-1"), new ConsumableId("B-1")], mismatch.Made);
    }

    [Fact]
    public async Task 設定を変えても頼んだプレートは取り消さずできたあと頼みを終えたら新しい設定でまた要るところになる()
    {
        var f = Setup();
        Stock(f, Near, DicingBladeA, "A-1", "A-2");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 1));
        var id = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None));
        f.Time.Advance(TimeSpan.FromMinutes(1));

        await SetAsync(f, (1, DicingBladeA, 2));

        Assert.NotNull(f.Service.PlateRequest(id)); // 頼みは、そのまま
        Assert.False(f.Service.CanDeliverToRequestedPlace(id));
        Assert.Empty(f.Service.PlateNeeds()); // もとの置き場所は、頼んでいるまま
        Assert.Empty(f.Service.PlateDestinationsFor(id)); // できる前は、頼んだ中身（1個）で比べる。合う置き場所はない

        await f.Service.ReportPlateMadeAsync(id, [new ConsumableId("A-1")], None);
        f.Service.ReleaseMadePlate(id); // 合う置き場所がないので、ステーションに置いたまま頼みを終える

        Assert.Null(f.Service.PlateRequest(id));
        Assert.Equal(2, f.Service.GetStationStock(DicingBladeA).Count); // 載せたものは、在庫に戻る
        Assert.Equal(new PlaceCount(DicingBladeA, 2), Assert.Single(Need(f, 1).Contents));
        Assert.Equal(T0.AddMinutes(1), Need(f, 1).NeededBy);
    }

    [Fact]
    public async Task 作れないことは置き場所ごとに1回だけ知らせ上位システムには補充だけを頼み空のプレートの不足は画面で知らせるだけにする()
    {
        var f = Setup();
        Stock(f, Near, DicingBladeA, "A-1");
        await SetAsync(f, (1, DicingBladeA, 3));
        var need = Need(f, 1);

        var lack = f.Service.PlateLackOf(need);
        await f.Service.NotifyPlateShortageAsync(need, lack, None);
        await f.Service.NotifyPlateShortageAsync(need, lack, None);

        Assert.Equal(new PlateLack([new PlaceCount(DicingBladeA, 2)], [Near, Far]), lack);
        var shortage = Assert.Single(f.Events.Published.OfType<PlateShortageNoticed>()); // 画面で知らせる（空のプレートが足りないステーションと、プレートの種類も）
        Assert.Equal((Plate, lack), (shortage.PlateType, shortage.Lack));
        Assert.Equal([(DicingBladeA, 2)], f.Upstream.Replenishments); // 上位へは、補充だけ（空のプレートの不足を送る口はない。domain/host-link.md「上位システムとの連携」の3つだけ）
        Assert.Empty(f.Upstream.SetupErrors);
    }

    [Fact]
    public async Task 頼む通信が失敗したら頼んだものとして扱い失敗したことを知らせる()
    {
        var f = Setup();
        Stock(f, Near, DicingBladeA, "A-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 1));
        f.Stations.FailPlates = true;

        var id = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None));

        Assert.NotNull(f.Service.PlateRequest(id)); // 状態は戻さない
        var failed = Assert.Single(f.Events.Published.OfType<ExternalCallFailed>());
        Assert.Equal((new StationPartner(Near), ExternalCall.PlateRequest), (failed.Partner, failed.Call));
    }

    [Fact]
    public async Task 通信をためる先を渡すと頼んだと記録して通信は送るまで出さない()
    {
        var f = Setup();
        Stock(f, Near, DicingBladeA, "A-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 1));
        var outbox = new OutboundCalls();

        var id = Assert.Single(await f.Service.RequestPlatesAsync(Near, [Need(f, 1)], outbox, None));

        Assert.NotNull(f.Service.PlateRequest(id)); // 頼んだと記録した
        Assert.Empty(f.Stations.Requests);
        await outbox.SendAsync(None);
        await outbox.SendAsync(None);
        Assert.Single(f.Stations.Requests); // 送ったものは2回出さない
    }

    [Fact]
    public async Task 通信は決まった時間で切り失敗として扱ってやり直さない()
    {
        var f = Setup();
        Stock(f, Near, DicingBladeA, "A-1");
        await f.Service.ReportEmptyPlatesAsync(Near, Plate, 1, ReportNumbers.Next(), None);
        await SetAsync(f, (1, DicingBladeA, 1));
        f.Stations.HangPlates = true;

        var requesting = f.Service.RequestPlatesAsync(Near, [Need(f, 1)], None);
        Assert.False(requesting.IsCompleted); // 応答を待っている
        f.Time.Advance(TimeSpan.FromSeconds(10));
        await requesting;

        Assert.Single(f.Stations.Requests); // 出し直さない
        Assert.Single(f.Events.Published.OfType<ExternalCallFailed>());
    }
}
