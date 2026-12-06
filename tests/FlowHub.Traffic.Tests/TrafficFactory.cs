using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.PathPlanning;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

/// <summary>テストで、交通整理の窓口を、本物の経路の計算（ルーティングと全台の経路の計画）で作る。</summary>
internal static class TrafficFactory
{
    /// <param name="fleetPlanner">全台の経路の計画。省略したら本物。輪になる計画を返す代わりなどに差し替える。</param>
    public static TrafficService Create(
        IMapStore mapStore,
        IEventPublisher publisher,
        TimeProvider timeProvider,
        ICommandNumberStore? commandNumbers = null,
        TrafficPlanningOptions? planning = null,
        IControlStatusStore? controlStatuses = null,
        IAgvAutoRegistrationStore? autoRegistrations = null,
        IPathPlanner? fleetPlanner = null) =>
        new(mapStore, publisher, timeProvider, new RoutePlanner(), fleetPlanner ?? new PrioritizedPlanner(timeProvider), commandNumbers, planning, controlStatuses, autoRegistrations);
}
