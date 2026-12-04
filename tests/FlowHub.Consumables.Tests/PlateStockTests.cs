using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;

namespace FlowHub.Consumables.Tests;

/// <summary>ステーションのプレートの様子、置き場所の様子、プレートを作れるかの判断のテスト（docs/domain.md「ステーション」「プレート」）。</summary>
public class PlateStockTests
{
    private static readonly DeviceId Device = new("D1");
    private static readonly StationId S1 = new("S1");
    private static readonly StationId S2 = new("S2");
    private static readonly PlateTypeId Plate = new("PL");
    private static readonly VarietyId CutterA = new("CA");
    private static readonly ConsumableId A1 = new("A-1");
    private static readonly ConsumableId A2 = new("A-2");
    private static readonly ConsumableId A3 = new("A-3");
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    private static PlateNeed Need(int place = 1, int count = 2, params ConsumableId[] designated) =>
        new(Device, place, ConsumableKind.Cutter, Plate, [new PlaceCount(CutterA, count)], designated, DevicePriority.Unranked, T0);

    private sealed record World(ConsumableLedger Ledger, PlateRequestBook Requests, StationPlateStock Plates)
    {
        public PlateMaking Making => new(Ledger, Requests, Plates);

        public void Stock(StationId station, params ConsumableId[] ids)
        {
            foreach (var id in ids)
            {
                Ledger.Put(new ConsumableItem(id, CutterA, ConsumableKind.Cutter, ConsumableCondition.New, new AtStation(station)));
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

        plates.ReportEmpty(S1, Plate, 3);
        plates.ReportEmpty(S1, other, 1);
        plates.ReportEmpty(S2, Plate, 2);
        plates.ReportEmpty(S1, Plate, 1);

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
        plates.ReportEmpty(S1, Plate, 1);
        plates.NoteRefused(S1);
        plates.NoteRefused(S2);

        plates.ReportEmpty(S1, Plate, 1); // 増えていない
        Assert.True(plates.IsRefused(S1));

        plates.ReportEmpty(S1, Plate, 2);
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

        plates.ReportEmpty(S1, Plate, 1);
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
        Assert.False(places.HasPlacedAt(new DeviceId("D2")));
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

    // ---- プレートを作れるか ----

    [Fact]
    public void 載せる品種と個数と空のプレートがそろうステーションで作れる()
    {
        var world = NewWorld();
        world.Stock(S1, A1, A2);
        world.Stock(S2, A3);
        world.Plates.ReportEmpty(S1, Plate, 1);
        world.Plates.ReportEmpty(S2, Plate, 1);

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
        world.Plates.ReportEmpty(S1, Plate, 2);
        world.Requests.Commit(world.Requests.Open(Need(place: 1), S1, T0)); // 2個と1枚を取る

        Assert.False(world.Making.CanMake(S1, Need(place: 2))); // 残りは1個
        Assert.True(world.Making.CanMake(S1, Need(place: 2, count: 1)));
        Assert.Equal(new PlateLack([new PlaceCount(CutterA, 1)], []), world.Making.LackOf(Need(place: 2), [S1]));

        world.Plates.ReportEmpty(S1, Plate, 1);
        Assert.False(world.Making.CanMake(S1, Need(place: 2, count: 1))); // 空のプレートも取ってある
    }

    [Fact]
    public void 指名したものがあればそれがあるステーションだけで作れ指名したぶんは在庫から引かない()
    {
        var world = NewWorld();
        world.Stock(S1, A1, A2);
        world.Stock(S2, A3);
        world.Plates.ReportEmpty(S1, Plate, 1);
        world.Plates.ReportEmpty(S2, Plate, 1);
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
}
