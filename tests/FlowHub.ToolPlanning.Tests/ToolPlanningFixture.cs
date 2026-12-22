using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.ToolPlanning.Application;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.ToolPlanning.Tests;

/// <summary>
/// テストで使う消耗品の搬送計画（<see cref="ToolPlanningService"/>）と、その相手（本物の消耗品の管理、偽物の配車・ステーション・上位システム、時計）の、共通の組み立て。
/// 装置やステーション、品種などの登録は、テストごとに <see cref="Consumables"/> へ行う。
/// 搬送計画には、本物の消耗品の管理を <see cref="Intercept"/> で包んで渡す（差し替えがなければ、本物と同じに動く。R3）。
/// </summary>
internal sealed record ToolPlanningFixture(
    ToolPlanningService Planning,
    ConsumablesService Consumables,
    FakeDispatching Dispatching,
    RecordingReplenishment Replenishment,
    NoStations Stations,
    FakeTimeProvider Time,
    Interceptor<IConsumablesPlanning> Intercept) : IDisposable
{
    /// <param name="start">時計の始まりの時刻。</param>
    /// <param name="publisher">搬送計画の発行先。省略したら、捨てる。</param>
    /// <param name="consumablesPublisher">消耗品の管理の発行先。省略したら、捨てる。</param>
    public static ToolPlanningFixture Create(DateTimeOffset start, IEventPublisher? publisher = null, IEventPublisher? consumablesPublisher = null)
    {
        var time = new FakeTimeProvider(start);
        var dispatching = new FakeDispatching();
        var replenishment = new RecordingReplenishment();
        var stations = new NoStations();
        var consumables = new ConsumablesService(dispatching, new RecordingTransferDesk(), stations, replenishment, consumablesPublisher ?? new IgnoringPublisher(), time);
        stations.PickFrom(consumables);
        var (intercepted, intercept) = Interceptor.Wrap<IConsumablesPlanning>(consumables);
        var planning = new ToolPlanningService(intercepted, dispatching, publisher ?? new IgnoringPublisher(), time);
        return new ToolPlanningFixture(planning, consumables, dispatching, replenishment, stations, time, intercept);
    }

    public void Dispose()
    {
        Planning.Dispose();
        Consumables.Dispose();
    }
}
