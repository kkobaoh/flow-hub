using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.ToolPlanning.Domain;
using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Tests;

/// <summary>搬送計画が選んだわけ（ステーションの選び方、往復のまとめ方）の文のテスト（backlog #27）。</summary>
public class PlanningReasonsTests
{
    private static readonly DeviceSerialNumber D1 = new("D1");
    private static readonly StationSerialNumber S1 = new("S1");
    private static readonly StationSerialNumber S2 = new("S2");
    private static readonly VarietyId DrillA = new("DR-A");
    private static readonly DateTimeOffset T0 = new(2026, 12, 5, 9, 0, 0, TimeSpan.Zero);
    private static readonly CarrierLoad Load = new(ConsumableKind.Peeler, new CarrierCarriage(new CarrierTypeId("CT"), 2));

    private static StationStock Stock(string id, StationSerialNumber station) => new(new ConsumableId(id), station);

    [Fact]
    public void 届ける往復には品種ごとに選んだステーションのわけと往復のまとめ方を付ける()
    {
        var plan = TripPlanner.PlanDeliveries(
            [new Shortage(D1, DrillA, 3, T0, Load)],
            new Dictionary<DeviceSerialNumber, int> { [D1] = 5 },
            _ => [Stock("A-1", S2), Stock("A-2", S2), Stock("A-3", S2), Stock("A-9", S1)],
            (_, _) => [],
            StationSelectionRule.Nearest,
            (station, _) => station == S1 ? 500 : 900);

        Assert.Equal(
            [
                "DR-A：S2 から（選び方は近い順。装置まで 900mm、要る 3個がそろう）。まとめ方：同じ装置・ステーション・消耗品の種類のものを、キャリアに 2個までまとめた（3個を 2往復に分けたうちの 1往復目で 2個）",
                "DR-A：S2 から（選び方は近い順。装置まで 900mm、要る 3個がそろう）。まとめ方：同じ装置・ステーション・消耗品の種類のものを、キャリアに 2個までまとめた（3個を 2往復に分けたうちの 2往復目で 1個）",
            ],
            plan.Trips.Select(t => t.Reason));
    }

    [Fact]
    public void そろわなければそろわないことを書き指名したものは指名したと書く()
    {
        var plan = TripPlanner.PlanDeliveries(
            [new Shortage(D1, DrillA, 2, T0, Load)],
            new Dictionary<DeviceSerialNumber, int> { [D1] = 5 },
            _ => [Stock("A-1", S2)],
            (_, _) => [Stock("A-7", S1)],
            StationSelectionRule.Oldest,
            (station, _) => station == S1 ? 500 : 900);

        Assert.Equal(
            [
                "DR-A：S1 から（指名したもの）。まとめ方：同じ装置・ステーション・消耗品の種類のものを、キャリアに 2個までまとめた（1往復で 1個）",
                "DR-A：S2 から（選び方は古いものから。古いものがある順に取る。装置まで 900mm、要る 1個がそろう）。まとめ方：同じ装置・ステーション・消耗品の種類のものを、キャリアに 2個までまとめた（1往復で 1個）",
            ],
            plan.Trips.Select(t => t.Reason));
        Assert.Equal("S2 から（選び方は近い順。装置まで 900mm、要る 3個のうち 1個がある）", StationChooser.SupplyReason(StationSelectionRule.Nearest, S2, 900, 3, 1));
    }

    [Fact]
    public void 返す先は出したステーションかそうでなければ一番近いところとそのわけ()
    {
        int? Distance(StationSerialNumber station) => station == S1 ? 300 : station == S2 ? 800 : null;

        Assert.Equal(new StationChoice(S2, "S2 へ（出したステーション。800mm）"), StationChooser.ReturnTo(ConsumableOrigin.From(S2), [S1, S2], Distance));
        Assert.Equal(
            new StationChoice(S1, "S1 へ（その種類を扱うステーションで一番近い。300mm。出したステーションはわからない）"),
            StationChooser.ReturnTo(ConsumableOrigin.Unknown, [S1, S2], Distance));
        Assert.Equal(
            new StationChoice(S1, "S1 へ（その種類を扱うステーションで一番近い。300mm。出したステーション S2 は、この種類を扱わない）"),
            StationChooser.ReturnTo(ConsumableOrigin.From(S2), [S1], Distance));
        Assert.Equal(
            new StationChoice(S1, "S1 へ（その種類を扱うステーションで一番近い。300mm。出したステーション S3 へは行けない）"),
            StationChooser.ReturnTo(ConsumableOrigin.From(new StationSerialNumber("S3")), [S1, new StationSerialNumber("S3")], Distance));
        Assert.Null(StationChooser.ReturnTo(ConsumableOrigin.Unknown, [new StationSerialNumber("S3")], Distance));
    }

    [Fact]
    public void 返す先の候補は渡した種類をすべて扱うステーションだけで種類がわからなければどこも候補にする()
    {
        var s3 = new StationSerialNumber("S3");
        StationSerialNumber[] all = [S1, S2, s3];
        IReadOnlyCollection<StationSerialNumber> Handling(ConsumableKind kind) => kind == ConsumableKind.Peeler ? [S1, s3] : [S2, s3];

        Assert.Equal([s3], StationChooser.HandlingAll([ConsumableKind.Peeler, ConsumableKind.Cutter], all, Handling));
        Assert.Equal([S1, s3], StationChooser.HandlingAll([ConsumableKind.Peeler, ConsumableKind.Peeler], all, Handling));
        Assert.Equal(all, StationChooser.HandlingAll([], all, Handling));
        Assert.Empty(StationChooser.HandlingAll([ConsumableKind.Peeler, ConsumableKind.Cutter], all, kind => kind == ConsumableKind.Peeler ? [S1] : [S2]));
    }

    [Fact]
    public void プレートを頼むステーションは選び方と距離と候補の数を書く()
    {
        Assert.Equal(
            new StationChoice(S1, "S1 に頼む（選び方は近い順。装置まで 300mm。作れるステーションは 2か所）"),
            StationChooser.PlateStation(StationSelectionRule.Nearest, [(S2, 800, 1), (S1, 300, 5)]));
        Assert.Equal(
            new StationChoice(S2, "S2 に頼む（選び方は古いものから。載せる品種の一番古いものがある。装置まで 800mm。作れるステーションは 2か所）"),
            StationChooser.PlateStation(StationSelectionRule.Oldest, [(S2, 800, 1), (S1, 300, 5)]));
        Assert.Null(StationChooser.PlateStation(StationSelectionRule.Nearest, []));
    }
}
