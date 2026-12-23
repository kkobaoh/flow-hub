using FlowHub.Map.Contracts;
using FlowHub.PathPlanning.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>
/// マップのスナップショットを、全台の経路の計画（PathPlanning）の入力の形に変える。
/// </summary>
internal static class PlanningMapFactory
{
    public static PlanningMap FromMap(MapSnapshot map)
    {
        ArgumentNullException.ThrowIfNull(map);

        return new PlanningMap(
            map.Panels.Select(panel => new PlanningNode(
                panel.Id.Value,
                CanRotate: !panel.IsDeadEnd,
                ForwardEntryOnly: panel.IsDeadEnd,
                BackwardExitOnly: panel.IsDeadEnd,
                IsStandby: panel.Type == PanelType.Standby)),
            map.Connections.Select(c => new PlanningEdge(c.From.Value, c.To.Value, c.DistanceMm, c.Heading.Degrees, c.OneWay)));
    }
}
