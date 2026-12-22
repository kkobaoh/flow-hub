using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.ToolPlanning.Domain;

namespace FlowHub.ToolPlanning.Tests;

/// <summary>割り当て済みの要求を、要らなくなったとして取りやめるかの判断（<see cref="UnneededRequests"/>）のテスト。</summary>
public class UnneededRequestsTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly VarietyId DrillA = new("DR-A");
    private static readonly VarietyId DrillB = new("DR-B");
    private static readonly ConsumableId A1 = new("A-1");
    private static readonly ConsumableId A2 = new("A-2");
    private static readonly ConsumableLocation AtStation = new AtStation(Station);
    private static readonly ConsumableLocation OnAgv = new OnAgv(new TransportId(1));
    private static readonly ConsumableLocation InStocker = new InStocker(Device, new SlotRef(1, 1));

    private static Func<ConsumableId, ConsumableLocation> Locations(params (ConsumableId Id, ConsumableLocation Location)[] locations) =>
        id => locations.Single(l => l.Id == id).Location;

    private static DeviceNeeds Needs(IReadOnlyDictionary<VarietyId, int>? shortages = null, params ConsumableId[] recoveries) =>
        new(
            shortages ?? new Dictionary<VarietyId, int>(),
            [.. recoveries.Select(id => new DeviceRecovery(id, ConsumableVariety.Of(DrillA), ConsumableKind.GrinderWheel, RecoveryReason.Discard))],
            FreeSlots: 0);

    // ---- 確かめるか ----

    [Fact]
    public void 回収する要求で積み込んだものがあればステーションへ運ぶ途中なので確かめない()
    {
        var check = UnneededRequests.Check(TripKind.Recovery, [A1, A2], Locations((A1, InStocker), (A2, OnAgv)));

        Assert.Equal(RequestCheck.KeepLoadedRecovery, check);
    }

    [Fact]
    public void 回収する要求でまだ積み込んでいなければ確かめる()
    {
        var check = UnneededRequests.Check(TripKind.Recovery, [A1], Locations((A1, InStocker)));

        Assert.Equal(RequestCheck.Evaluate, check);
    }

    [Fact]
    public void 届ける要求で装置で降ろし終えていればもう届いているので確かめない()
    {
        var check = UnneededRequests.Check(TripKind.Delivery, [A1, A2], Locations((A1, InStocker), (A2, new AtTransferUnit(Device, SlotHint.None))));

        Assert.Equal(RequestCheck.KeepDelivered, check);
    }

    [Fact]
    public void 届ける要求でステーションか車上に残っているものがあれば確かめる()
    {
        Assert.Equal(RequestCheck.Evaluate, UnneededRequests.Check(TripKind.Delivery, [A1, A2], Locations((A1, InStocker), (A2, AtStation))));
        Assert.Equal(RequestCheck.Evaluate, UnneededRequests.Check(TripKind.Delivery, [A1], Locations((A1, OnAgv))));
    }

    [Fact]
    public void 回収する要求は最初に積み込んだものが見つかったらほかの所在を聞かない()
    {
        // 記録から消えたもの（所在を聞くと例外になる）が後ろにあっても、判断できる
        var check = UnneededRequests.Check(TripKind.Recovery, [A1, A2], id => id == A1 ? OnAgv : throw new InvalidOperationException("聞かないはず"));

        Assert.Equal(RequestCheck.KeepLoadedRecovery, check);
    }

    // ---- まだ要るか ----

    [Fact]
    public void 届ける要求は運んでいる品種のどれかが装置で不足していれば要る()
    {
        var needs = Needs(new Dictionary<VarietyId, int> { [DrillB] = 1 });
        ConsumableVariety VarietyOf(ConsumableId id) => ConsumableVariety.Of(id == A1 ? DrillA : DrillB);

        Assert.True(UnneededRequests.IsStillNeeded(TripKind.Delivery, [A1, A2], needs, VarietyOf));
        Assert.False(UnneededRequests.IsStillNeeded(TripKind.Delivery, [A1], needs, VarietyOf));
    }

    [Fact]
    public void 届ける要求で品種のわからないものは不足を補わないので要らない()
    {
        var needs = Needs(new Dictionary<VarietyId, int> { [DrillA] = 1 });

        Assert.False(UnneededRequests.IsStillNeeded(TripKind.Delivery, [A1], needs, _ => ConsumableVariety.Unknown));
    }

    [Fact]
    public void 回収する要求は運んでいる消耗品のどれかがまだ回収が要れば要る()
    {
        var needs = Needs(shortages: null, A2);

        Assert.True(UnneededRequests.IsStillNeeded(TripKind.Recovery, [A1, A2], needs, _ => ConsumableVariety.Of(DrillA)));
        Assert.False(UnneededRequests.IsStillNeeded(TripKind.Recovery, [A1], needs, _ => ConsumableVariety.Of(DrillA)));
    }
}
