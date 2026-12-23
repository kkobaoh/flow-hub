using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Domain;

/// <summary>積んだまま止まっているプレートの行き先。</summary>
internal abstract record HeldPlateDecision
{
    private HeldPlateDecision()
    {
    }

    /// <summary>その置き場所へ届ける。</summary>
    public sealed record DeliverTo(PlateDestination Destination) : HeldPlateDecision;

    /// <summary>出したステーションへ返す。</summary>
    public sealed record ReturnToStation : HeldPlateDecision;

    /// <summary>どこへも行けないので、積んだまま待つ。</summary>
    public sealed record Wait(PlateWaitReason Reason) : HeldPlateDecision;
}

/// <summary>回収するプレートの行き先。</summary>
internal abstract record PlateRecoveryDecision
{
    private PlateRecoveryDecision()
    {
    }

    /// <summary>そのステーションへ返す。</summary>
    public sealed record ReturnTo(StationChoice Choice) : PlateRecoveryDecision;

    /// <summary>返す先がないので、頼まずに待つ。</summary>
    public sealed record Wait(PlateWaitReason Reason) : PlateRecoveryDecision;
}

/// <summary>
/// プレートの計画（届け先、頼むステーション、回収の返す先、待つわけ）。docs/domain/consumables.md「プレート」「配車」。副作用のない計算。
/// </summary>
internal static class PlatePlanner
{
    /// <summary>
    /// プレートの届け先：届け先にできる置き場所を、プレートを頼む順（<see cref="PlateSequence"/>）に並べて、行ける最初のところ。どこへも行けなければ null。
    /// </summary>
    /// <param name="reachable">その装置へ行けるか。</param>
    public static PlateDestination? ChooseDestination(IEnumerable<PlateDestination> destinations, Func<DeviceSerialNumber, bool> reachable)
    {
        ArgumentNullException.ThrowIfNull(destinations);
        ArgumentNullException.ThrowIfNull(reachable);
        return PlateSequence.Sort(destinations).FirstOrDefault(d => reachable(d.Device));
    }

    /// <summary>
    /// 積んだまま止まっているプレートの行き先（プレートは丸ごと交換なので、一部だけ届けることはしない）。
    /// 行ける届け先があれば、そこへ届ける。なければ、出したステーションへ返す。ステーションにも行けなければ、積んだまま待つ。
    /// </summary>
    /// <param name="stationReachable">出したステーションへ行けるか。</param>
    public static HeldPlateDecision DecideHeld(IEnumerable<PlateDestination> destinations, Func<DeviceSerialNumber, bool> reachable, bool stationReachable)
    {
        if (ChooseDestination(destinations, reachable) is { } destination)
        {
            return new HeldPlateDecision.DeliverTo(destination);
        }

        return stationReachable ? new HeldPlateDecision.ReturnToStation() : new HeldPlateDecision.Wait(PlateWaitReason.HeldPlateUnreachable);
    }

    /// <summary>
    /// プレートを頼むステーション：作れるステーションのうち、装置まで行けるところから、選び方で選ぶ（<see cref="StationChooser.PlateStation"/>）。
    /// どこへも行けなければ null。
    /// </summary>
    /// <param name="candidates">作れるステーションと、装置までの経路の距離（行けなければ null）。</param>
    public static StationChoice? ChooseMakingStation(StationSelectionRule rule, IReadOnlyList<(PlateStationCandidate Candidate, int? Distance)> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        return StationChooser.PlateStation(
            rule,
            [.. candidates
                .Where(c => c.Distance is not null)
                .Select(c => (c.Candidate.Station, c.Distance!.Value, c.Candidate.OldestArrival))]);
    }

    /// <summary>
    /// 回収するプレートを返すステーション（<see cref="StationChooser.ReturnToMostIssued"/>）。返す先がなければ、待つわけ
    /// （そのプレートの種類を扱うステーションがない、行けない）。
    /// </summary>
    /// <param name="distanceFromDevice">装置からステーションまでの経路の距離（行けなければ null）。</param>
    public static PlateRecoveryDecision DecideRecovery(PlateRecovery recovery, Func<StationSerialNumber, int?> distanceFromDevice)
    {
        ArgumentNullException.ThrowIfNull(recovery);
        if (StationChooser.ReturnToMostIssued(ReturnedLoad.OnPlate, recovery.Origins, recovery.Handling, distanceFromDevice) is { } choice)
        {
            return new PlateRecoveryDecision.ReturnTo(choice);
        }

        return new PlateRecoveryDecision.Wait(recovery.Handling.Count == 0 ? PlateWaitReason.NoStationForKind : PlateWaitReason.ReturnStationUnreachable);
    }
}
