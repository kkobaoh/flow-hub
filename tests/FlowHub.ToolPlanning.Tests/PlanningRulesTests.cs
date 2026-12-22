using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.ToolPlanning.Domain;
using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Tests;

/// <summary>搬送計画の Domain の決まり（要求の台帳、時刻の覚え、優先度、積んだままのものの行き先）のテスト。</summary>
public class PlanningRulesTests
{
    private static readonly DeviceSerialNumber D1 = new("D1");
    private static readonly DeviceSerialNumber D2 = new("D2");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly VarietyId DrillA = new("DR-A");
    private static readonly VarietyId DrillB = new("DR-B");
    private static readonly ConsumableId A1 = new("A-1");
    private static readonly ConsumableId A2 = new("A-2");
    private static readonly ConsumableId B1 = new("B-1");
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
    private static readonly CarrierLoad Load = new(ConsumableKind.GrinderWheel, new CarrierCarriage(new CarrierTypeId("CT"), 2));

    private static Trip Delivery(params ConsumableId[] cargo) => new(TripKind.Delivery, D1, Station, Load, cargo, TransportPriority.Unranked, T0);

    private static Shortage Lacking(DeviceSerialNumber device, VarietyId variety, int count, int minutes = 0, TransportPriority? priority = null) =>
        new(device, variety, count, T0.AddMinutes(minutes), Load) { Priority = priority ?? TransportPriority.Unranked };

    private static CarriedConsumable Carried(ConsumableId id, VarietyId variety, bool deliverable = true) =>
        new(id, ConsumableVariety.Of(variety), deliverable, DeviceTarget.None);

    // ---- 要求の台帳 ----

    [Fact]
    public void 割り当てたあとに取りやめたら要求を消し予約を解く消耗品を返す()
    {
        var book = new TripBook();
        book.NoteRequested(new TransportId(1), Delivery(A1, A2));

        var cancellation = book.Cancel(new TransportId(1), loaded: false);

        Assert.Equal([A1, A2], cancellation.Released);
        Assert.Null(cancellation.PlateToRedeliver);
        Assert.Empty(book.Requests);
        Assert.Empty(book.Held);
    }

    [Fact]
    public void ものを積んだまま止まった搬送を覚え全部を届けるか返したら外す()
    {
        var book = new TripBook();
        var first = new TransportId(1);
        book.NoteRequested(first, Delivery(A1, A2));
        book.Cancel(first, loaded: true);
        Assert.Equal([first], book.Held);

        // AGV 自身を搬送元にして、一部だけ届ける
        var partial = new TransportId(2);
        book.NoteRequested(partial, new CarriedTrip(first, [A1], new CarriedDestination.Deliver(D1, CargoRemains: true)));
        Assert.True(book.HasCarriedTripFor(first));
        book.Complete(partial);
        Assert.Equal([first], book.Held); // まだ積んだまま

        var rest = new TransportId(3);
        book.NoteRequested(rest, new CarriedTrip(first, [A2], CarriedDestination.Return));
        book.Complete(rest);
        Assert.Empty(book.Held);
        Assert.False(book.HasCarriedTripFor(first));
    }

    [Fact]
    public void AGV自身を搬送元にした要求を取りやめてもものは最初に積んだ搬送のまま()
    {
        var book = new TripBook();
        var first = new TransportId(1);
        book.NoteRequested(first, Delivery(A1));
        book.Cancel(first, loaded: true);
        book.NoteRequested(new TransportId(2), new CarriedTrip(first, [A1], new CarriedDestination.Deliver(D1, CargoRemains: false)));

        var cancellation = book.Cancel(new TransportId(2), loaded: true);

        Assert.Equal([A1], cancellation.Released);
        Assert.Equal([first], book.Held);
        Assert.Empty(book.CarriedTrips);
    }

    [Fact]
    public void プレートを積む前に取りやめたらまた届け積んだあとなら届け直さない()
    {
        var book = new TripBook();
        book.NotePlateRequested(new TransportId(1), new PlateRequestId(7));
        book.NotePlateRequested(new TransportId(2), new PlateRequestId(8));

        Assert.Equal(new PlateRequestId(7), book.Cancel(new TransportId(1), loaded: false).PlateToRedeliver);
        Assert.Null(book.Cancel(new TransportId(2), loaded: true).PlateToRedeliver);
        Assert.Empty(book.PlateTrips);
        Assert.Equal([new TransportId(2)], book.Held);
    }

    [Fact]
    public void 要求の中身は届けるか回収するかとAGVからの届けか返しかで出す()
    {
        var book = new TripBook();
        book.NoteRequested(new TransportId(1), Delivery(A1) with { Method = TransportMethod.OneTimeKanban });
        book.NoteRequested(new TransportId(2), Delivery(A2) with { Kind = TripKind.Recovery });
        book.NoteRequested(new TransportId(3), new CarriedTrip(new TransportId(9), [B1], new CarriedDestination.Deliver(D1, CargoRemains: false)));
        book.NoteRequested(new TransportId(4), new CarriedTrip(new TransportId(9), [B1], CarriedDestination.Return));

        Assert.Equal(
            [
                (TransportPurpose.Delivery, TransportMethod.OneTimeKanban),
                (TransportPurpose.Recovery, TransportMethod.Kanban),
                (TransportPurpose.DeliveryFromAgv, TransportMethod.OneTimeKanban),
                (TransportPurpose.ReturnFromAgv, TransportMethod.OneTimeKanban),
            ],
            book.Summaries().Select(t => (t.Purpose, t.Method)));
        Assert.Equal(new TransportId(2), book.RequestContaining(A2)!.Value.Transport);
        Assert.Null(book.RequestContaining(B1)); // AGV 自身を搬送元にした要求は入れない

        book.ForgetRequest(new TransportId(1));
        book.ForgetCarriedTrip(new TransportId(3));
        Assert.Equal(2, book.Summaries().Count);
    }

    // ---- 時刻の覚え ----

    [Fact]
    public void 不足を最初に見つけた時刻を続いているあいだは変えず続かなくなったら忘れる()
    {
        var clock = new NeedClock();

        Assert.Equal(T0, clock.ShortageSince(D1, DrillA, T0));
        Assert.Equal(T0, clock.ShortageSince(D1, DrillA, T0.AddMinutes(5)));
        clock.ShortageSince(D2, DrillA, T0);

        clock.KeepShortages(D1, [DrillB]); // D1 の DR-A は、もう不足していない
        Assert.Equal(T0.AddMinutes(9), clock.ShortageSince(D1, DrillA, T0.AddMinutes(9)));
        Assert.Equal(T0, clock.ShortageSince(D2, DrillA, T0.AddMinutes(9))); // ほかの装置のものは変えない
    }

    [Fact]
    public void 回収が要ると最初に判断した時刻も同じに覚える()
    {
        var clock = new NeedClock();
        clock.RecoverySince(A1, T0);
        clock.RecoverySince(A2, T0);

        clock.KeepRecoveries([A1]);

        Assert.Equal(T0, clock.RecoverySince(A1, T0.AddMinutes(5)));
        Assert.Equal(T0.AddMinutes(5), clock.RecoverySince(A2, T0.AddMinutes(5)));
    }

    // ---- 優先度と、運ぶものの設定 ----

    [Fact]
    public void 回収の優先度は不整合が一番先で設定にある品種は装置ごとの優先度でほかは順位なし()
    {
        static DevicePriority Rank2(VarietyId variety) => DevicePriority.Rank(2);
        var known = ConsumableVariety.Of(DrillA);

        Assert.Equal(TransportPriority.First, TransportPriorities.OfRecovery(new DeviceRecovery(A1, known, ConsumableKind.GrinderWheel, RecoveryReason.Mismatch), Rank2));
        Assert.Equal(TransportPriority.Rank(2), TransportPriorities.OfRecovery(new DeviceRecovery(A1, known, ConsumableKind.GrinderWheel, RecoveryReason.Surplus), Rank2));
        Assert.Equal(TransportPriority.Unranked, TransportPriorities.OfRecovery(new DeviceRecovery(A1, ConsumableVariety.Unknown, ConsumableKind.GrinderWheel, RecoveryReason.Discard), Rank2));
        Assert.Equal(TransportPriority.Unranked, TransportPriorities.Of(DevicePriority.Unranked));
    }

    [Fact]
    public void 専用AGV搬送の消耗品の種類だけキャリアの設定を読める()
    {
        var process = new ProcessTypeId("ピール");
        var byAgv = new ConsumableKindSettings(ConsumableKind.GrinderWheel, process, Load.Carriage);
        var onPlate = new ConsumableKindSettings(ConsumableKind.DicingBlade, process, new PlateCarriage(new PlateTypeId("PL")));

        Assert.True(Carriages.IsCarriedByAgv(byAgv));
        Assert.False(Carriages.IsCarriedByAgv(onPlate));
        Assert.Equal(Load, Carriages.LoadOf(byAgv));
        Assert.Throws<InvalidOperationException>(() => Carriages.LoadOf(onPlate));
    }

    // ---- 搬送の中身と、プレートを頼む順 ----

    [Fact]
    public void 搬送の中身は品種のIDの順に数えわからないものは最後()
    {
        var counts = CargoCounts.ByVariety([ConsumableVariety.Unknown, ConsumableVariety.Of(DrillB), ConsumableVariety.Of(DrillA), ConsumableVariety.Of(DrillB)]);

        Assert.Equal(
            [new CargoCount(ConsumableVariety.Of(DrillA), 1), new CargoCount(ConsumableVariety.Of(DrillB), 2), new CargoCount(ConsumableVariety.Unknown, 1)],
            counts);
    }

    [Fact]
    public void プレートの搬送の中身はできる前は頼んだ中身で数え指名があれば1回きりのカンバン()
    {
        var requested = new PlateRequestRecord(
            new PlateRequestId(1), D1, 1, Station, new PlateTypeId("PL"), [new PlaceCount(DrillA, 2)], [], T0, PlateRequestStage.Accepted, [], UnansweredNoticed: false);
        var made = requested with { Stage = PlateRequestStage.Made, Made = [A1, B1], Designated = [A1] };
        ConsumableVariety VarietyOf(ConsumableId id) => id == A1 ? ConsumableVariety.Of(DrillA) : ConsumableVariety.Unknown;

        var plate = new PlateAtPlace(new PlateTypeId("PL"), D1, 1);
        Assert.Equal(new TransportDescription(TransportPurpose.Delivery, TransportMethod.Kanban, [new CargoCount(ConsumableVariety.Of(DrillA), 2)], []) { Plate = plate }, CargoCounts.OfPlate(requested, VarietyOf));
        Assert.Equal(
            new TransportDescription(TransportPurpose.Delivery, TransportMethod.OneTimeKanban, [new CargoCount(ConsumableVariety.Of(DrillA), 1), new CargoCount(ConsumableVariety.Unknown, 1)], [A1, B1]) { Plate = plate },
            CargoCounts.OfPlate(made, VarietyOf));
    }

    [Fact]
    public void プレートは優先度の順で同じなら必要時刻と装置と置き場所の順に頼む()
    {
        static PlateNeed Need(DeviceSerialNumber device, int place, DevicePriority priority, int minutes) =>
            new(device, place, ConsumableKind.DicingBlade, new PlateTypeId("PL"), [new PlaceCount(DrillA, 1)], [], priority, T0.AddMinutes(minutes));

        var sorted = PlateRequestOrder.Sort(
        [
            Need(D2, 1, DevicePriority.Unranked, 0),
            Need(D1, 2, DevicePriority.Rank(2), 5),
            Need(D1, 1, DevicePriority.Rank(2), 5),
            Need(D2, 2, DevicePriority.Rank(2), 1),
            Need(D2, 3, DevicePriority.Rank(1), 9),
        ]);

        Assert.Equal([(D2, 3), (D2, 2), (D1, 1), (D1, 2), (D2, 1)], sorted.Select(n => (n.Device, n.Place)));
    }

    // ---- 積んだままのものの行き先 ----

    [Fact]
    public void 必要な装置がなければ全部を返す()
    {
        var freeSlots = new Dictionary<DeviceSerialNumber, int> { [D1] = 0, [D2] = 2 };

        Assert.IsType<CarriedDecision.ReturnAll>(CarriedPlanner.Decide([Carried(A1, DrillA)], [], freeSlots));
        Assert.IsType<CarriedDecision.ReturnAll>(CarriedPlanner.Decide([Carried(A1, DrillA)], [Lacking(D1, DrillA, 1)], freeSlots)); // 空きがない
        Assert.IsType<CarriedDecision.ReturnAll>(CarriedPlanner.Decide([Carried(A1, DrillA)], [Lacking(D2, DrillB, 1)], freeSlots)); // 品種が違う
        Assert.IsType<CarriedDecision.ReturnAll>(CarriedPlanner.Decide([Carried(A1, DrillA, deliverable: false)], [Lacking(D2, DrillA, 1)], freeSlots));
    }

    [Fact]
    public void 優先度が一番先の装置にだけ不足している品種を空きの数まで届け残りがあれば積んだまま()
    {
        var freeSlots = new Dictionary<DeviceSerialNumber, int> { [D1] = 2, [D2] = 2 };
        CarriedConsumable[] carried = [Carried(A1, DrillA), Carried(A2, DrillA), Carried(B1, DrillB)];
        Shortage[] shortages =
        [
            Lacking(D1, DrillA, 1, minutes: 0),
            Lacking(D2, DrillA, 2, minutes: 5, priority: TransportPriority.Rank(1)),
            Lacking(D2, DrillB, 1, minutes: 3, priority: TransportPriority.Rank(1)),
        ];

        var deliver = Assert.IsType<CarriedDecision.DeliverTo>(CarriedPlanner.Decide(carried, shortages, freeSlots));

        Assert.Equal(D2, deliver.Device); // 優先度が先（必要時刻は D1 のほうが早い）
        Assert.Equal([B1, A1], deliver.Picks); // 必要時刻の早い DR-B から、空きの2個まで
        Assert.Equal(T0.AddMinutes(3), deliver.NeededBy);
        Assert.True(deliver.CargoRemains);
    }

    [Fact]
    public void 積んでいるものを全部届けるなら残らない()
    {
        var deliver = Assert.IsType<CarriedDecision.DeliverTo>(
            CarriedPlanner.Decide([Carried(A1, DrillA)], [Lacking(D1, DrillA, 3)], new Dictionary<DeviceSerialNumber, int> { [D1] = 4 }));

        Assert.Equal([A1], deliver.Picks);
        Assert.False(deliver.CargoRemains);
    }

    [Fact]
    public void プレートを回収する搬送を積む前に取りやめたらまた頼み積んだあとなら積んだまま止まる()
    {
        var book = new TripBook();
        var recovery = new PlateRecoveryTrip(D1, 1, new PlateTypeId("PL"), [A1]);
        book.NoteRequested(new TransportId(1), recovery);
        book.NoteRequested(new TransportId(2), recovery with { Place = 2 });
        Assert.Equal((TransportPurpose.Recovery, TransportMethod.Kanban), (book.Summaries()[0].Purpose, book.Summaries()[0].Method));

        Assert.Equal(recovery, book.Cancel(new TransportId(1), loaded: false).PlateRecoveryToRetry);
        Assert.Null(book.Cancel(new TransportId(2), loaded: true).PlateRecoveryToRetry);
        Assert.Equal([new TransportId(2)], book.Held);
        Assert.Empty(book.Summaries());
    }

    [Fact]
    public void 指名したものが行けないステーションにあれば届けずに待っているものとして返す()
    {
        var plan = TripPlanner.PlanDeliveries(
            [Lacking(D1, DrillA, 1)],
            new Dictionary<DeviceSerialNumber, int> { [D1] = 1 },
            _ => [],
            (_, _) => [new StationStock(A1, Station)],
            StationSelectionRule.Nearest,
            (_, _) => null); // どのステーションからも行けない

        Assert.Empty(plan.Trips);
        Assert.Equal([A1], plan.UnreachableDesignated);
    }

    [Fact]
    public void 出すIDを頼んでいる途中の往復のぶんを不足から引きなくなった品種は外す()
    {
        Trip[] picking =
        [
            Delivery() with { PickCounts = [new PickCount(DrillA, 2)] },
            Delivery() with { PickCounts = [new PickCount(DrillA, 1), new PickCount(DrillB, 3)] },
            new Trip(TripKind.Delivery, D2, Station, Load, [], TransportPriority.Unranked, T0) { PickCounts = [new PickCount(DrillA, 5)] }, // ほかの装置のぶんは引かない
        ];
        var shortages = new Dictionary<VarietyId, int> { [DrillA] = 4, [DrillB] = 3 };

        var remaining = PendingPicks.Remaining(D1, shortages, picking);

        Assert.Equal([KeyValuePair.Create(DrillA, 1)], remaining);
    }

    [Fact]
    public void 頼んでいる途中の往復がなければ不足はそのまま()
    {
        var shortages = new Dictionary<VarietyId, int> { [DrillA] = 2 };

        Assert.Equal([KeyValuePair.Create(DrillA, 2)], PendingPicks.Remaining(D1, shortages, []));
    }
}
