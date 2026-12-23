using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.ToolPlanning.Domain;

namespace FlowHub.ToolPlanning.Tests;

/// <summary>プレートの計画（<see cref="PlatePlanner"/>：届け先、頼むステーション、回収の返す先と待つわけ）のテスト。</summary>
public class PlatePlannerTests
{
    private static readonly DeviceSerialNumber D1 = new("D1");
    private static readonly DeviceSerialNumber D2 = new("D2");
    private static readonly StationSerialNumber S1 = new("S1");
    private static readonly StationSerialNumber S2 = new("S2");
    private static readonly DateTimeOffset T0 = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    private static PlateDestination Destination(DeviceSerialNumber device, int place, int minutes, DevicePriority? priority = null) =>
        new(device, place, priority ?? DevicePriority.Unranked, T0.AddMinutes(minutes));

    private static PlateRecovery Recovery(IReadOnlyList<ConsumableOrigin> origins, params StationSerialNumber[] handling) =>
        new(D1, 1, new PlateTypeId("P"), DevicePriority.Unranked, T0, PlateRecoveryReason.AllDiscarded, origins, handling, []);

    // ---- 届け先 ----

    [Fact]
    public void 届け先はプレートを頼む順に並べて行ける最初の置き場所()
    {
        var later = Destination(D1, 1, minutes: 10);
        var earlier = Destination(D2, 1, minutes: 0);

        Assert.Equal(earlier, PlatePlanner.ChooseDestination([later, earlier], _ => true));
        Assert.Equal(later, PlatePlanner.ChooseDestination([later, earlier], device => device == D1));
        Assert.Null(PlatePlanner.ChooseDestination([later, earlier], _ => false));
    }

    [Fact]
    public void 積んだまま止まったプレートは行ける置き場所へ届ける()
    {
        var destination = Destination(D1, 2, minutes: 0);

        var decision = PlatePlanner.DecideHeld([destination], _ => true, stationReachable: true);

        Assert.Equal(new HeldPlateDecision.DeliverTo(destination), decision);
    }

    [Fact]
    public void 積んだまま止まったプレートは行ける置き場所がなければ出したステーションへ返し行けなければ待つ()
    {
        var destination = Destination(D1, 2, minutes: 0);

        Assert.IsType<HeldPlateDecision.ReturnToStation>(PlatePlanner.DecideHeld([destination], _ => false, stationReachable: true));
        Assert.Equal(
            new HeldPlateDecision.Wait(PlateWaitReason.HeldPlateUnreachable),
            PlatePlanner.DecideHeld([], _ => true, stationReachable: false));
    }

    // ---- 頼むステーション ----

    [Fact]
    public void プレートを頼むステーションは行けるところから選び方で選ぶ()
    {
        IReadOnlyList<(PlateStationCandidate Candidate, int? Distance)> candidates =
        [
            (new PlateStationCandidate(S1, OldestArrival: 1), 500),
            (new PlateStationCandidate(S2, OldestArrival: 2), 100),
        ];

        Assert.Equal(S2, PlatePlanner.ChooseMakingStation(StationSelectionRule.Nearest, candidates)?.Station);
        Assert.Equal(S1, PlatePlanner.ChooseMakingStation(StationSelectionRule.Oldest, candidates)?.Station);
    }

    [Fact]
    public void 行けないステーションには頼まずどこにも行けなければ選ばない()
    {
        IReadOnlyList<(PlateStationCandidate Candidate, int? Distance)> candidates =
        [
            (new PlateStationCandidate(S1, OldestArrival: 1), null),
            (new PlateStationCandidate(S2, OldestArrival: 2), 100),
        ];

        Assert.Equal(S2, PlatePlanner.ChooseMakingStation(StationSelectionRule.Oldest, candidates)?.Station);
        Assert.Null(PlatePlanner.ChooseMakingStation(StationSelectionRule.Nearest, [(new PlateStationCandidate(S1, 1), null)]));
    }

    // ---- 回収 ----

    [Fact]
    public void 回収するプレートは出したステーションへ返す()
    {
        var decision = PlatePlanner.DecideRecovery(Recovery([ConsumableOrigin.From(S2)], S1, S2), _ => 100);

        Assert.Equal(S2, Assert.IsType<PlateRecoveryDecision.ReturnTo>(decision).Choice.Station);
    }

    [Fact]
    public void 出したステーションが混ざったプレートはいちばん多く出したところへ同じ数なら装置に近いほうへ返す()
    {
        var (from1, from2) = (ConsumableOrigin.From(S1), ConsumableOrigin.From(S2));
        StationChoice Choose(params ConsumableOrigin[] origins) =>
            Assert.IsType<PlateRecoveryDecision.ReturnTo>(PlatePlanner.DecideRecovery(Recovery(origins, S1, S2), station => station == S1 ? 100 : 800)).Choice;

        Assert.Equal(
            new StationChoice(S2, "S2 へ（載っている 3個のうち 2個を出したステーションで、候補のうち出した数がいちばん多い。800mm）"),
            Choose(from1, from2, from2));
        Assert.Equal(
            new StationChoice(S1, "S1 へ（載っている 3個のうち 1個を出したステーションで、候補のうち出した数がいちばん多い。同じ数のステーションのうち装置から一番近い。100mm）"),
            Choose(from2, from1, ConsumableOrigin.Unknown));
    }

    [Fact]
    public void 回収するプレートの種類を扱うステーションがなければ返す先がわからないので待つ()
    {
        var decision = PlatePlanner.DecideRecovery(Recovery([ConsumableOrigin.Unknown]), _ => 100);

        Assert.Equal(new PlateRecoveryDecision.Wait(PlateWaitReason.NoStationForKind), decision);
    }

    [Fact]
    public void 回収するプレートを返すステーションへ行けなければ待つ()
    {
        var decision = PlatePlanner.DecideRecovery(Recovery([ConsumableOrigin.From(S1)], S1, S2), _ => null);

        Assert.Equal(new PlateRecoveryDecision.Wait(PlateWaitReason.ReturnStationUnreachable), decision);
    }
}
