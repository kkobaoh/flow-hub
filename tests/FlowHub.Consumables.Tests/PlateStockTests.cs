using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>ステーションのプレートの様子、置き場所の様子、プレートを作れるかの判断のテスト（docs/domain/consumables.md「ステーション」「プレート」）。</summary>
public class PlateStockTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber S1 = new("S1");
    private static readonly StationSerialNumber S2 = new("S2");
    private static readonly PlateTypeId Plate = new("PL");
    private static readonly VarietyId DicingBladeA = new("DA");
    private static readonly ConsumableId A1 = new("A-1");
    private static readonly ConsumableId A2 = new("A-2");
    private static readonly ConsumableId A3 = new("A-3");
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    private static PlateNeed Need(int place = 1, int count = 2, params ConsumableId[] designated) =>
        new(Device, place, ConsumableKind.DicingBlade, Plate, [new PlaceCount(DicingBladeA, count)], designated, DevicePriority.Unranked, T0);

    private sealed record World(ConsumableLedger Ledger, PlateRequestBook Requests, StationPlateStock Plates)
    {
        public PlateMaking Making => new(Ledger, Requests, Plates);

        public void Stock(StationSerialNumber station, params ConsumableId[] ids)
        {
            foreach (var id in ids)
            {
                Ledger.Put(new ConsumableItem(id, DicingBladeA, ConsumableKind.DicingBlade, ConsumableCondition.New, new AtStation(station)));
                Ledger.NoteArrival(id, new AtStation(station), T0);
            }
        }
    }

    private static World NewWorld() => new(new ConsumableLedger(), new PlateRequestBook(), new StationPlateStock());

    // ---- ステーションのプレートの様子 ----

    [Fact]
    public void 空のプレートは知らせを正としステーションとプレートの種類ごとに持つ()
    {
        var plates = new StationPlateStock();
        var other = new PlateTypeId("PM");

        plates.ReportEmpty(S1, Plate, 3, ReportNumbers.Next());
        plates.ReportEmpty(S1, other, 1, ReportNumbers.Next());
        plates.ReportEmpty(S2, Plate, 2, ReportNumbers.Next());
        plates.ReportEmpty(S1, Plate, 1, ReportNumbers.Next());

        Assert.Equal(1, plates.Empty(S1, Plate));
        Assert.Equal(0, plates.Empty(S2, other));
        Assert.Equal([new PlateTypeCount(Plate, 1), new PlateTypeCount(other, 1)], plates.EmptyAt(S1));
        Assert.Equal([new EmptyPlateCount(S1, 1), new EmptyPlateCount(S2, 2)], plates.EmptyOf(Plate));

        plates.ForgetPlateType(other);
        plates.ForgetStation(S2);
        Assert.Equal([new PlateTypeCount(Plate, 1)], plates.EmptyAt(S1));
        Assert.Empty(plates.EmptyAt(S2));
    }

    [Fact]
    public void 作れないと応答したステーションには空のプレートか在庫が増えるまで頼まない()
    {
        var plates = new StationPlateStock();
        plates.ReportEmpty(S1, Plate, 1, ReportNumbers.Next());
        plates.NoteRefused(S1);
        plates.NoteRefused(S2);

        plates.ReportEmpty(S1, Plate, 1, ReportNumbers.Next()); // 増えていない
        Assert.True(plates.IsRefused(S1));

        plates.ReportEmpty(S1, Plate, 2, ReportNumbers.Next());
        plates.NoteStockArrived(S2);
        Assert.False(plates.IsRefused(S1));
        Assert.False(plates.IsRefused(S2));
    }

    [Fact]
    public void 空のプレートが足りないことは増えるまでに1回だけ知らせる()
    {
        var plates = new StationPlateStock();

        Assert.True(plates.NoteShort(S1, Plate));
        Assert.False(plates.NoteShort(S1, Plate));

        plates.ReportEmpty(S1, Plate, 1, ReportNumbers.Next());
        Assert.True(plates.NoteShort(S1, Plate));
    }

    // ---- 置き場所の様子 ----

    [Fact]
    public void 置き場所はプレートを置くとふさがり要るようになった時刻は設定を変えた時刻()
    {
        var places = new PlatePlaceBook();

        Assert.Equal(T0, places.NeededSince(Device, 1, T0)); // 覚えていなければ、今の時刻
        places.NoteSettingChanged(Device, 1, T0.AddMinutes(-5));
        Assert.Equal(T0.AddMinutes(-5), places.NeededSince(Device, 1, T0));
        places.NoteSettingRemoved(Device, 1);
        Assert.Equal(T0, places.NeededSince(Device, 1, T0));

        places.Place(Device, 2, Plate);
        Assert.True(places.IsPlaced(Device, 2));
        Assert.False(places.IsPlaced(Device, 1));
        Assert.True(places.HasPlacedAt(Device));
        Assert.False(places.HasPlacedAt(new DeviceSerialNumber("D2")));
    }

    [Fact]
    public void 作れないことは置き場所ごとに頼むまでに1回だけ知らせる()
    {
        var places = new PlatePlaceBook();

        Assert.True(places.NoteShortage(Device, 1));
        Assert.False(places.NoteShortage(Device, 1));
        Assert.True(places.NoteShortage(Device, 2));

        places.NoteRequested(Device, 1);
        Assert.True(places.NoteShortage(Device, 1));
    }

    // ---- プレートの要る置き場所 ----

    /// <summary>装置 D1（置き場所3枚）。置き場所1に DA を2個（優先度1）、置き場所2に DA を1個、置き場所3は0個の設定。</summary>
    private static ConsumablesCatalog CatalogWithPlaces()
    {
        var catalog = new ConsumablesCatalog();
        catalog.RegisterProcessType(new ProcessTypeId("カット"));
        catalog.RegisterPlateType(new PlateTypeSettings(Plate, 5));
        catalog.RegisterKind(new ConsumableKindSettings(ConsumableKind.DicingBlade, new ProcessTypeId("カット"), new PlateCarriage(Plate)));
        catalog.RegisterVariety(DicingBladeA, ConsumableKind.DicingBlade);
        catalog.RegisterDevice(new DeviceLayout(Device, new FlowHub.Map.Contracts.PanelId("D"), [], PlatePlaces: 3));
        catalog.PutSetting(Device, new DeviceStockerSetting(
            new Dictionary<VarietyId, int>(),
            new Dictionary<VarietyId, DevicePriority>(),
            new Dictionary<int, PlatePlaceSetting>
            {
                [1] = new(new Dictionary<VarietyId, int> { [DicingBladeA] = 2 }) { Priority = DevicePriority.Rank(1) },
                [2] = new(new Dictionary<VarietyId, int> { [DicingBladeA] = 1 }),
                [3] = new(new Dictionary<VarietyId, int> { [DicingBladeA] = 0 }),
            }));
        return catalog;
    }

    [Fact]
    public void プレートが要るのは設定が1個以上で置いてあるプレートも頼んだプレートもない置き場所()
    {
        var world = NewWorld();
        var catalog = CatalogWithPlaces();
        var places = new PlatePlaceBook();
        places.NoteSettingChanged(Device, 1, T0.AddMinutes(-10));

        var needs = PlateNeedFinder.Find(catalog, world.Ledger, world.Requests, places, T0);

        Assert.Equal([1, 2], needs.Select(n => n.Place)); // 置き場所3は0個
        Assert.Equal(new PlateNeed(Device, 1, ConsumableKind.DicingBlade, Plate, [new PlaceCount(DicingBladeA, 2)], [], DevicePriority.Rank(1), T0.AddMinutes(-10)), needs[0]);
        Assert.Equal(T0, needs[1].NeededBy); // 覚えていなければ、今の時刻

        world.Requests.Commit(world.Requests.Open(needs[0], S1, T0));
        places.Place(Device, 2, Plate);
        Assert.Empty(PlateNeedFinder.Find(catalog, world.Ledger, world.Requests, places, T0));
    }

    [Fact]
    public void 確かめてくださいの置き場所はプレートが要るに入れず人が解くまで確かめるのを待つ置き場所に出す()
    {
        var world = NewWorld();
        var catalog = CatalogWithPlaces();
        var places = new PlatePlaceBook();

        Assert.True(places.MarkNeedsCheck(Device, 1));
        Assert.False(places.MarkNeedsCheck(Device, 1)); // もう確かめてくださいの状態
        Assert.True(places.NeedsCheck(Device, 1));
        Assert.True(places.HasNeedsCheckAt(Device));
        Assert.False(places.HasNeedsCheckAt(new DeviceSerialNumber("D2")));

        Assert.Equal([2], PlateNeedFinder.Find(catalog, world.Ledger, world.Requests, places, T0).Select(n => n.Place));
        Assert.Equal([(Device, 1)], PlateNeedFinder.AwaitingCheck(catalog, world.Requests, places));

        Assert.True(places.ResolveCheck(Device, 1));
        Assert.False(places.ResolveCheck(Device, 1)); // もう解いた
        Assert.False(places.NeedsCheck(Device, 1));
        Assert.Equal([1, 2], PlateNeedFinder.Find(catalog, world.Ledger, world.Requests, places, T0).Select(n => n.Place));
        Assert.Empty(PlateNeedFinder.AwaitingCheck(catalog, world.Requests, places));
    }

    [Fact]
    public void 確かめるのを待つ置き場所に出すのは設定が1個以上でプレートも頼みもないところだけ()
    {
        var world = NewWorld();
        var catalog = CatalogWithPlaces(); // 置き場所3は0個
        var places = new PlatePlaceBook();
        places.MarkNeedsCheck(Device, 1);
        places.MarkNeedsCheck(Device, 2);
        places.MarkNeedsCheck(Device, 3);
        places.Place(Device, 2, Plate); // プレートがあれば、もともと頼まない

        Assert.Equal([(Device, 1)], PlateNeedFinder.AwaitingCheck(catalog, world.Requests, places));
    }

    [Fact]
    public void 要る置き場所にはその装置へ指名した載せる品種の消耗品を付ける()
    {
        var world = NewWorld();
        world.Stock(S1, A2, A1);
        world.Ledger.Designate(A2, Device);
        world.Ledger.Designate(A1, Device);

        var needs = PlateNeedFinder.Find(CatalogWithPlaces(), world.Ledger, world.Requests, new PlatePlaceBook(), T0);

        Assert.Equal([A1, A2], needs[0].Designated);
    }

    [Fact]
    public void 頼んだ中身が今の置き場所の設定と同じかを確かめる()
    {
        var world = NewWorld();
        var catalog = CatalogWithPlaces();
        var change = Assert.IsType<PlateRequestChange.Saved>(world.Requests.Open(Need(place: 1, count: 2), S1, T0));

        Assert.True(PlateNeedFinder.MatchesSetting(catalog, change.Record));
        Assert.False(PlateNeedFinder.MatchesSetting(catalog, change.Record with { Place = 2 })); // 個数が違う
        Assert.False(PlateNeedFinder.MatchesSetting(catalog, change.Record with { Place = 9 })); // 設定がない
    }

    // ---- プレートを作れるか ----

    [Fact]
    public void 載せる品種と個数と空のプレートがそろうステーションで作れる()
    {
        var world = NewWorld();
        world.Stock(S1, A1, A2);
        world.Stock(S2, A3);
        world.Plates.ReportEmpty(S1, Plate, 1, ReportNumbers.Next());
        world.Plates.ReportEmpty(S2, Plate, 1, ReportNumbers.Next());

        Assert.True(world.Making.CanMake(S1, Need()));
        Assert.False(world.Making.CanMake(S2, Need())); // 1個しかない
        Assert.True(world.Making.CanMake(S2, Need(count: 1)));
    }

    [Fact]
    public void 空のプレートがなければ作れず足りないわけに出す()
    {
        var world = NewWorld();
        world.Stock(S1, A1, A2);

        Assert.False(world.Making.CanMake(S1, Need()));
        Assert.Equal(new PlateLack([], [S1, S2]), world.Making.LackOf(Need(), [S1, S2]));
    }

    [Fact]
    public void 頼んでいる途中のプレートのぶんの在庫と空のプレートは取ってあるものとして数えない()
    {
        var world = NewWorld();
        world.Stock(S1, A1, A2, A3);
        world.Plates.ReportEmpty(S1, Plate, 2, ReportNumbers.Next());
        world.Requests.Commit(world.Requests.Open(Need(place: 1), S1, T0)); // 2個と1枚を取る

        Assert.False(world.Making.CanMake(S1, Need(place: 2))); // 残りは1個
        Assert.True(world.Making.CanMake(S1, Need(place: 2, count: 1)));
        Assert.Equal(new PlateLack([new PlaceCount(DicingBladeA, 1)], []), world.Making.LackOf(Need(place: 2), [S1]));

        world.Plates.ReportEmpty(S1, Plate, 1, ReportNumbers.Next());
        Assert.False(world.Making.CanMake(S1, Need(place: 2, count: 1))); // 空のプレートも取ってある
    }

    [Fact]
    public void 指名したものがあればそれがあるステーションだけで作れ指名したぶんは在庫から引かない()
    {
        var world = NewWorld();
        world.Stock(S1, A1, A2);
        world.Stock(S2, A3);
        world.Plates.ReportEmpty(S1, Plate, 1, ReportNumbers.Next());
        world.Plates.ReportEmpty(S2, Plate, 1, ReportNumbers.Next());
        Assert.True(world.Ledger.Designate(A1, Device)); // 指名すると、だれでも使える在庫から外れる

        Assert.True(world.Making.CanMake(S1, Need(count: 2, designated: A1))); // 指名した1個と、在庫の1個
        Assert.False(world.Making.CanMake(S2, Need(count: 1, designated: A1))); // 指名したものが S2 にない
        Assert.False(world.Making.CanMake(S1, Need(count: 2))); // 指名なしでは、在庫は1個
    }

    [Fact]
    public void 一番古いものの入庫した順を返しなければ一番あと()
    {
        var world = NewWorld();
        world.Stock(S1, A1, A2);

        Assert.Equal(world.Ledger.ArrivalOrder(A1), world.Making.OldestArrivalAt(S1, Need()));
        Assert.Equal(long.MaxValue, world.Making.OldestArrivalAt(S2, Need()));
    }

    // ---- 積んだまま止まったプレートの届け先 ----

    [Fact]
    public void 積んだプレートの届け先は載っている現物と同じ設定で空いている置き場所ともとの届け先()
    {
        var world = NewWorld();
        var catalog = CatalogWithPlaces(); // 置き場所1は DA を2個、置き場所2は DA を1個
        var places = new PlatePlaceBook();
        var change = Assert.IsType<PlateRequestChange.Saved>(world.Requests.Open(Need(place: 1, count: 2), S1, T0));
        world.Requests.Commit(change);

        // 2個載っていれば、もとの届け先（置き場所1）。1個しか載っていなければ、置き場所2
        Assert.Equal([1], PlateNeedFinder.DestinationsFor(catalog, world.Requests, places, change.Record, [DicingBladeA, DicingBladeA], T0).Select(d => d.Place));
        Assert.Equal([2], PlateNeedFinder.DestinationsFor(catalog, world.Requests, places, change.Record, [DicingBladeA], T0).Select(d => d.Place));

        places.Place(Device, 2, Plate); // プレートが置いてあるところには届けない
        Assert.Empty(PlateNeedFinder.DestinationsFor(catalog, world.Requests, places, change.Record, [DicingBladeA], T0));
    }

    [Fact]
    public void 確かめてくださいの置き場所は積んだプレートの届け先にしない()
    {
        var world = NewWorld();
        var catalog = CatalogWithPlaces();
        var places = new PlatePlaceBook();
        var change = Assert.IsType<PlateRequestChange.Saved>(world.Requests.Open(Need(place: 1, count: 2), S1, T0));
        world.Requests.Commit(change);

        places.MarkNeedsCheck(Device, 2);

        Assert.Empty(PlateNeedFinder.DestinationsFor(catalog, world.Requests, places, change.Record, [DicingBladeA], T0));
    }

    [Fact]
    public void ほかのプレートを頼んでいる置き場所と品種のわからないものが載ったプレートは届け先がない()
    {
        var world = NewWorld();
        var catalog = CatalogWithPlaces();
        var places = new PlatePlaceBook();
        var first = Assert.IsType<PlateRequestChange.Saved>(world.Requests.Open(Need(place: 1, count: 2), S1, T0));
        world.Requests.Commit(first);
        world.Requests.Commit(world.Requests.Open(Need(place: 2, count: 1), S1, T0));

        Assert.Empty(PlateNeedFinder.DestinationsFor(catalog, world.Requests, places, first.Record, [DicingBladeA], T0)); // 置き場所2は、ほかの頼みがある
        Assert.Empty(PlateNeedFinder.DestinationsFor(catalog, world.Requests, places, first.Record, [DicingBladeA, null], T0));
        Assert.Empty(PlateNeedFinder.DestinationsFor(catalog, world.Requests, places, first.Record, [], T0));
    }

    // ---- プレートの回収 ----

    [Fact]
    public void 回収を決められるのはプレートのある置き場所で1回だけで決めた時刻は変えない()
    {
        var places = new PlatePlaceBook();
        Assert.False(places.DecideRecovery(Device, 1, T0, PlateRecoveryReason.DeviceInstruction)); // プレートがない

        places.Place(Device, 1, Plate);
        Assert.True(places.DecideRecovery(Device, 1, T0, PlateRecoveryReason.AllDiscarded));
        Assert.False(places.DecideRecovery(Device, 1, T0.AddMinutes(5), PlateRecoveryReason.DeviceInstruction));

        Assert.Equal([(Device, 1, T0, PlateRecoveryReason.AllDiscarded)], places.RecoveriesToRequest());
        Assert.True(places.IsRecoveryDecided(Device, 1));
    }

    [Fact]
    public void 回収の搬送を頼んだら頼むものから外れ積む前に取りやめたらまた頼む()
    {
        var places = new PlatePlaceBook();
        places.Place(Device, 1, Plate);
        places.DecideRecovery(Device, 1, T0, PlateRecoveryReason.DeviceInstruction);

        places.NoteRecoveryRequested(Device, 1, new FlowHub.Dispatching.Contracts.TransportId(5));
        Assert.Empty(places.RecoveriesToRequest());

        places.NoteRecoveryCanceled(Device, 1);
        Assert.Single(places.RecoveriesToRequest());
    }

    [Fact]
    public void 積んだら置き場所が空き要るようになった時刻は空いた時刻になる()
    {
        var places = new PlatePlaceBook();
        places.NoteSettingChanged(Device, 1, T0);
        places.Place(Device, 1, Plate);
        places.DecideRecovery(Device, 1, T0, PlateRecoveryReason.DeviceInstruction);

        Assert.True(places.Lift(Device, 1, T0.AddMinutes(20)));

        Assert.False(places.IsPlaced(Device, 1));
        Assert.False(places.IsRecoveryDecided(Device, 1));
        Assert.Equal(T0.AddMinutes(20), places.NeededSince(Device, 1, T0.AddHours(1)));
        Assert.False(places.Lift(Device, 1, T0)); // もうない
    }

    [Fact]
    public void 回収の決定を取り消してもプレートは置き場所にあるまま()
    {
        var places = new PlatePlaceBook();
        places.Place(Device, 1, Plate);
        places.DecideRecovery(Device, 1, T0, PlateRecoveryReason.DeviceInstruction);

        places.ForgetRecovery(Device, 1);

        Assert.True(places.IsPlaced(Device, 1));
        Assert.Empty(places.RecoveriesToRequest());
        Assert.True(places.DecideRecovery(Device, 1, T0.AddMinutes(5), PlateRecoveryReason.DeviceInstruction)); // 装置の指示が来れば、また決める
    }

    [Fact]
    public void 置き場所のプレートの荷の参照は装置と置き場所の番号を読み戻せる()
    {
        var odd = new DeviceSerialNumber("LINE:2");

        Assert.True(PlacedPlateCargo.TryParse(PlacedPlateCargo.Of(odd, 12), out var device, out var place));
        Assert.Equal((odd, 12), (device, place));
        Assert.False(PlacedPlateCargo.TryParse("plate:3", out _, out _));
        Assert.False(PlacedPlateCargo.TryParse("placed-plate:0:D1", out _, out _));
        Assert.False(PlacedPlateCargo.TryParse("placed-plate:x:D1", out _, out _));
        Assert.False(PlacedPlateCargo.TryParse("placed-plate:1:", out _, out _));
        Assert.False(PlateCargo.TryParse(PlacedPlateCargo.Of(Device, 1), out _)); // 頼んだプレートの参照とは取り違えない
    }
}
