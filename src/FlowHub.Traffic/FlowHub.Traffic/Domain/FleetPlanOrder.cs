using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>全台の計画での役（計画で動かすか、どんなわけで動かせない障害物にするか）。</summary>
internal enum PlanningRole
{
    /// <summary>計画で動かす（システムが動かす AGV と、マニュアルの行き先）。</summary>
    Participant,

    /// <summary>人が動かす（マニュアルの1つずつの動作、ロック、切り離しから戻す位置リセット待ち）。システムの判断では動かさない。</summary>
    HeldByPerson,

    /// <summary>待ちの輪を解くために逃がしている（逃がす先までの予約を押さえて走っているので、ほかの AGV はそれを避ける）。</summary>
    Escaping,

    /// <summary>位置リセット待ち。動かせないが、止まっている（再開したら立て直す）ものとは扱わない。</summary>
    ResettingPosition,

    /// <summary>止まっている：異常、緊急停止が長引いた。再開したら、計画を立て直す。</summary>
    Stopped,
}

/// <summary>
/// 全台の計画で、どの AGV を動かし、どの AGV を障害物にするかと、動かす AGV を計画する順番（docs/domain/traffic.md「全台の経路の計画」）。
/// </summary>
internal static class FleetPlanOrder
{
    /// <summary>全台の計画での役。</summary>
    public static PlanningRole RoleOf(AgvOperation agv)
    {
        ArgumentNullException.ThrowIfNull(agv);
        if (!agv.IsSystemControlled && !agv.IsManualMoving)
        {
            return PlanningRole.HeldByPerson;
        }

        if (agv.EscapingTo is not null)
        {
            return PlanningRole.Escaping;
        }

        if (agv.IsObstacle)
        {
            return agv.Travel.Status == AgvState.ResettingPosition ? PlanningRole.ResettingPosition : PlanningRole.Stopped;
        }

        return PlanningRole.Participant;
    }

    /// <summary>動かせない障害物にする役か。</summary>
    public static bool IsObstacle(PlanningRole role) => role switch
    {
        PlanningRole.Participant => false,
        PlanningRole.HeldByPerson or PlanningRole.Escaping or PlanningRole.ResettingPosition or PlanningRole.Stopped => true,
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "想定していない計画での役です。"),
    };

    /// <summary>
    /// 計画する順番：マニュアルの行き先が一番先。行き先のない AGV（キャリアが下がっていて止まり続けるものも）は最後。
    /// 行き先のある AGV は、搬送の必要時刻が早い順（必要時刻のない移動はそのあと）、同じなら頼まれた順、それも同じなら ID の順。
    /// </summary>
    public static IReadOnlyList<T> Order<T>(IEnumerable<T> participants) where T : AgvOperation =>
        [.. participants
            .OrderBy(e => !e.IsManualMoving)
            .ThenBy(e => e.Destination is null || e.Travel.Carrier != CarrierState.Raised)
            .ThenBy(e => e.NeededBy is null)
            .ThenBy(e => e.NeededBy)
            .ThenBy(e => e.RequestOrder)
            .ThenBy(e => e.Travel.Id.Value, StringComparer.Ordinal)];
}
