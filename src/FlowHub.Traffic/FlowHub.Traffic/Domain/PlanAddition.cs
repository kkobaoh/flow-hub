using FlowHub.Map.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>
/// 動かす頼みの AGV を、全台の計画を立て直さずに一番あとに足せるか（docs/domain/traffic.md「全台の経路の計画」）。
/// </summary>
internal enum PlanAdditionCheck
{
    /// <summary>足せる。</summary>
    CanAdd,

    /// <summary>まだ一度も全台の計画を立てていない。</summary>
    NotPlannedYet,

    /// <summary>足す AGV がまだ動いている（渡した指示か、残りの経路がある）。</summary>
    StillMoving,

    /// <summary>足す AGV が今いるパネルを、ほかの AGV がこれから通る予定（足すと、互いに待って止まる）。</summary>
    OnOthersRoute,
}

/// <summary>
/// 1台だけ足す判断。
/// </summary>
internal static class PlanAddition
{
    /// <param name="planned">全台の計画を、一度でも立てたか。</param>
    /// <param name="moving">足す AGV に、渡した指示か、残りの経路があるか。</param>
    /// <param name="position">足す AGV が今いるパネル。</param>
    /// <param name="othersRemainingPanels">ほかの AGV ごとの、これから使うパネルの並び。</param>
    public static PlanAdditionCheck Check(bool planned, bool moving, PanelId position, IEnumerable<IReadOnlyList<PanelId>> othersRemainingPanels)
    {
        ArgumentNullException.ThrowIfNull(othersRemainingPanels);
        if (!planned)
        {
            return PlanAdditionCheck.NotPlannedYet;
        }

        if (moving)
        {
            return PlanAdditionCheck.StillMoving;
        }

        return othersRemainingPanels.Any(panels => panels.Contains(position)) ? PlanAdditionCheck.OnOthersRoute : PlanAdditionCheck.CanAdd;
    }
}
