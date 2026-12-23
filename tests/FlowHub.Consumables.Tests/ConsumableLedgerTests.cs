using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>消耗品の台帳（記録、予約、指名、入庫した順、出したステーション）のテスト。</summary>
public class ConsumableLedgerTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly DeviceSerialNumber Other = new("D2");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly VarietyId DrillA = new("DR-A");
    private static readonly ConsumableId A1 = new("A-1");
    private static readonly ConsumableId A2 = new("A-2");
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    private static ConsumableItem AtStation(ConsumableId id, ConsumableCondition condition = ConsumableCondition.New, NeedsCheckReason check = NeedsCheckReason.NotNeeded) =>
        new(id, DrillA, ConsumableKind.GrinderWheel, condition, new AtStation(Station), check);

    /// <summary>ステーションに A-1 と A-2 が、この順で入庫した台帳。</summary>
    private static ConsumableLedger Stocked()
    {
        var ledger = new ConsumableLedger();
        foreach (var (id, minutes) in new[] { (A1, 0), (A2, 1) })
        {
            ledger.Put(AtStation(id));
            ledger.NoteArrival(id, new AtStation(Station), T0.AddMinutes(minutes));
        }

        return ledger;
    }

    [Fact]
    public void 記録を置き換えると前の記録を返す()
    {
        var ledger = new ConsumableLedger();

        Assert.Null(ledger.Put(AtStation(A1)));
        var before = ledger.Put(AtStation(A1) with { Condition = ConsumableCondition.Used });

        Assert.Equal(ConsumableCondition.New, before!.Condition);
        Assert.Equal(ConsumableCondition.Used, ledger[A1].Condition);
        Assert.True(ledger.Contains(A1));
        Assert.Null(ledger.Find(A2));
        Assert.Throws<KeyNotFoundException>(() => ledger[A2]);
    }

    [Fact]
    public void 装置とステーションにあるものは移したり消したりしてもいつも記録どおりに引ける()
    {
        var ledger = Stocked();
        Assert.Equal([A1, A2], ledger.InStation(Station).Select(c => c.Id).OrderBy(id => id.Value, StringComparer.Ordinal));
        Assert.Empty(ledger.InDevice(Device));

        ledger.Put(ledger[A1] with { Location = new OnAgv(new TransportId(1)) }); // どちらでもない所
        Assert.Equal(A2, Assert.Single(ledger.InStation(Station)).Id);

        // 装置の中のどこにあっても、その装置にあるものとして引ける
        ConsumableLocation[] places = [new AtTransferUnit(Device, SlotHint.None), new InStocker(Device, new SlotRef(1, 1)), new InProcessing(Device, ProcessingHome.Unknown), new LostInSlot(Device, new SlotRef(1, 1)), new OnPlate(Device, 1)];
        foreach (var place in places)
        {
            ledger.Put(ledger[A1] with { Location = place });
            Assert.Equal(place, Assert.Single(ledger.InDevice(Device)).Location);
        }

        ledger.Put(ledger[A1] with { Location = new InStocker(Other, new SlotRef(1, 1)) });
        Assert.Empty(ledger.InDevice(Device));
        Assert.Equal(A1, Assert.Single(ledger.InDevice(Other)).Id);

        var restore = ledger.Snapshot();
        ledger.Drop(A1);
        ledger.Erase(A2);
        Assert.Empty(ledger.InDevice(Other));
        Assert.Empty(ledger.InStation(Station));

        restore(); // 保存に失敗して戻したときも、合っている
        Assert.Equal(A1, Assert.Single(ledger.InDevice(Other)).Id);
        Assert.Equal(A2, Assert.Single(ledger.InStation(Station)).Id);
    }

    [Fact]
    public void 装置にあるものはIDの順で起動したときに戻した記録も引ける()
    {
        var source = new ConsumableLedger();
        source.Put(AtStation(A2) with { Location = new InStocker(Device, new SlotRef(1, 1)) });
        source.Put(AtStation(A1) with { Location = new InStocker(Device, new SlotRef(1, 2)) });
        var ledger = new ConsumableLedger();
        foreach (var id in new[] { A2, A1 })
        {
            ledger.Restore(source.RecordOf(id, arrivedUnregistered: false)!);
        }

        Assert.Equal([A1, A2], ledger.InDevice(Device).Select(c => c.Id));
    }

    [Fact]
    public void ステーションを出たら出したステーションを覚えステーションにあるあいだはわからない()
    {
        var ledger = Stocked();
        Assert.Null(ledger.OriginOf(A1)); // まだステーションにある

        ledger.Put(ledger[A1] with { Location = new OnAgv(new TransportId(1)) });
        Assert.Equal(Station, ledger.OriginOf(A1));

        ledger.Put(ledger[A1] with { Location = new InStocker(Device, new SlotRef(1, 1)) });
        Assert.Equal(Station, ledger.OriginOf(A1)); // 装置に入っても、出したステーションは覚えている

        ledger.Put(ledger[A1] with { Location = new AtStation(Station) });
        Assert.Null(ledger.OriginOf(A1));
        Assert.Null(ledger.OriginOf(new ConsumableId("X-9")));
    }

    [Fact]
    public void 記録を消すと出したステーションも忘れ手入力で消したときは残る()
    {
        var ledger = Stocked();
        var onAgv = new OnAgv(new TransportId(1));
        ledger.Put(ledger[A1] with { Location = onAgv });
        ledger.Put(ledger[A2] with { Location = onAgv });

        var dropped = ledger.Drop(A1);
        ledger.Erase(A2);

        Assert.Equal(A1, dropped!.Id);
        Assert.Null(ledger.Drop(A1));
        ledger.Put(new ConsumableItem(A1, DrillA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 1))));
        ledger.Put(new ConsumableItem(A2, DrillA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new InStocker(Device, new SlotRef(1, 2))));
        Assert.Null(ledger.OriginOf(A1));
        Assert.Equal(Station, ledger.OriginOf(A2));
    }

    [Fact]
    public void 入庫した順はステーションに入ったときだけ付く()
    {
        var ledger = Stocked();
        ledger.NoteArrival(A1, new InStocker(Device, new SlotRef(1, 1)), T0.AddHours(1)); // ステーションでなければ、何もしない

        Assert.True(ledger.ArrivalOrder(A1) < ledger.ArrivalOrder(A2));
        Assert.Equal(T0.AddMinutes(1), ledger.ArrivedAt(A2));

        ledger.ForgetArrival(A1);
        Assert.Equal(0, ledger.ArrivalOrder(A1));
    }

    [Fact]
    public void 届けられるのはステーションにある要確認でない新品で出庫を頼んでいないもの()
    {
        var ledger = Stocked();

        Assert.True(ledger.IsDeliverable(ledger[A1]));
        Assert.False(ledger.IsDeliverable(AtStation(A1, ConsumableCondition.Used)));
        Assert.False(ledger.IsDeliverable(AtStation(A1, check: NeedsCheckReason.IdMismatch)));
        Assert.False(ledger.IsDeliverable(ledger[A1] with { Variety = null }));
        Assert.False(ledger.IsDeliverable(ledger[A1] with { Location = new OnAgv(new TransportId(1)) }));

        ledger.RequestShipping(A1, DateTimeOffset.UnixEpoch);
        Assert.False(ledger.IsDeliverable(ledger[A1]));
        Assert.True(ledger.IsShipping(A1));
    }

    [Fact]
    public void 届ける予約か指名をしたものはだれでも使える在庫から外れる()
    {
        var ledger = Stocked();

        ledger.ReserveForDelivery(A1, Device);
        Assert.True(ledger.Designate(A2, Other));

        Assert.False(ledger.IsFreeStock(ledger[A1]));
        Assert.False(ledger.IsFreeStock(ledger[A2]));
        Assert.Equal([ledger[A1]], ledger.ReservedFor(Device));
        Assert.True(ledger.TryGetDeliveryTarget(A1, out var target));
        Assert.Equal(Device, target);
        Assert.True(ledger.HasDeliveryTo(Device));
        Assert.True(ledger.HasDesignationTo(Other));
        Assert.True(ledger.HasDeliveries);
    }

    [Fact]
    public void 指名できるのは届けられて予約も指名もないものだけ()
    {
        var ledger = Stocked();
        ledger.ReserveForDelivery(A1, Device);

        Assert.False(ledger.Designate(A1, Device)); // 届ける予約がある
        Assert.True(ledger.Designate(A2, Device));
        Assert.False(ledger.Designate(A2, Other)); // もう指名している
        Assert.False(ledger.Designate(new ConsumableId("X-9"), Device)); // 登録されていない
        Assert.True(ledger.TryGetDesignation(A2, out var device));
        Assert.Equal(Device, device);
    }

    [Fact]
    public void 指名した消耗品は装置と品種ごとに予約していないものを入庫した順に返す()
    {
        var ledger = Stocked();
        ledger.Designate(A2, Device);
        ledger.Designate(A1, Device);

        Assert.Equal([A1, A2], ledger.UnreservedDesignated(Device, DrillA));
        Assert.Empty(ledger.UnreservedDesignated(Other, DrillA));
        Assert.Empty(ledger.UnreservedDesignated(Device, new VarietyId("DR-B")));
        Assert.Equal(2, ledger.DesignatedTo(Device).Count);

        ledger.ReserveForDelivery(A1, Device);
        Assert.Equal([A2], ledger.UnreservedDesignated(Device, DrillA));
    }

    [Fact]
    public void 条件に合わなくなった指名は外し取り消すと指名していた装置を返す()
    {
        var ledger = Stocked();
        ledger.Designate(A1, Device);
        ledger.Designate(A2, Device);
        ledger.Put(ledger[A1] with { Location = new OnAgv(new TransportId(1)) }); // 積み込んだ

        ledger.ForgetInvalidDesignations();

        Assert.False(ledger.IsDesignated(A1));
        Assert.True(ledger.CancelDesignation(A2, out var device));
        Assert.Equal(Device, device);
        Assert.False(ledger.CancelDesignation(A2, out _));
    }

    [Fact]
    public void 搬送の要求を取りやめたら届ける予約と回収の予約だけを解く()
    {
        var ledger = Stocked();
        ledger.ReserveForDelivery(A1, Device);
        ledger.ReserveForRecovery(A1);
        ledger.RequestDiscard(A1, Device);
        ledger.RequestShipping(A1, DateTimeOffset.UnixEpoch);

        ledger.ReleasePlanned(A1);

        Assert.False(ledger.IsReservedForDelivery(A1));
        Assert.False(ledger.IsReservedForRecovery(A1));
        Assert.True(ledger.IsDiscardRequested(A1));
        Assert.True(ledger.IsShipping(A1));

        ledger.ReleaseAll(A1);
        Assert.False(ledger.IsDiscardRequested(A1));
        Assert.False(ledger.IsShipping(A1));
    }

    [Fact]
    public void 装置で降ろしたら届ける予約を積み込んだら回収の予約と廃棄リクエストを外す()
    {
        var ledger = Stocked();
        ledger.ReserveForDelivery(A1, Device);
        ledger.ReserveForRecovery(A2);
        ledger.RequestDiscard(A2, Device);

        ledger.ForgetAfterDeviceTransfer(TransferSide.Unload, A1);
        ledger.ForgetAfterDeviceTransfer(TransferSide.Unload, A2); // 降ろしただけでは、回収の予約は残る
        Assert.False(ledger.IsReservedForDelivery(A1));
        Assert.True(ledger.IsReservedForRecovery(A2));
        Assert.Contains(A2, ledger.Recoveries);

        ledger.ForgetAfterDeviceTransfer(TransferSide.Load, A2);
        Assert.False(ledger.IsReservedForRecovery(A2));
        Assert.False(ledger.IsDiscardRequested(A2));
        Assert.False(ledger.HasRecoveries);
    }

    [Fact]
    public void 搬送で積んでいる消耗品をIDの順に返す()
    {
        var ledger = Stocked();
        var transport = new TransportId(3);
        ledger.Put(ledger[A2] with { Location = new OnAgv(transport) });
        ledger.Put(ledger[A1] with { Location = new OnAgv(transport) });

        Assert.Equal([A1, A2], ledger.Carried(transport).Select(c => c.Id));
        Assert.Empty(ledger.Carried(new TransportId(4)));
    }

    [Fact]
    public void 待っていることは消耗品とわけごとに1回で予約したか所在が変わったらまた知らせられる()
    {
        var ledger = Stocked();

        Assert.True(ledger.NoteWaiting(A1, TransportWaitReason.DesignatedStationUnreachable));
        Assert.False(ledger.NoteWaiting(A1, TransportWaitReason.DesignatedStationUnreachable));
        Assert.True(ledger.NoteWaiting(A1, TransportWaitReason.ReturnStationUnreachable)); // わけが違えば、別に知らせる
        Assert.False(ledger.NoteWaiting(new ConsumableId("X-9"), TransportWaitReason.ReturnStationUnreachable)); // 記録にない

        ledger.ReserveForDelivery(A1, Device);
        Assert.True(ledger.NoteWaiting(A1, TransportWaitReason.DesignatedStationUnreachable));

        ledger.Put(ledger[A1] with { Condition = ConsumableCondition.Used }); // 所在が変わらなければ、そのまま
        Assert.False(ledger.NoteWaiting(A1, TransportWaitReason.DesignatedStationUnreachable));
        ledger.Put(ledger[A1] with { Location = new OnAgv(new TransportId(1)) });
        Assert.True(ledger.NoteWaiting(A1, TransportWaitReason.DesignatedStationUnreachable));
    }
}
