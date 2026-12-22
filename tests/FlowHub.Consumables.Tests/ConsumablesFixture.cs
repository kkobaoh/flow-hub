using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// テストで使う消耗品の管理（<see cref="ConsumablesService"/>）の、共通の組み立て。
/// テストごとに違うところ（偽物、時計、発行先、保存先）だけを渡す。渡さなかったところは、何もしない偽物になる。
/// </summary>
internal static class ConsumablesFixture
{
    /// <summary>時計を渡さなかったときの、始まりの時刻。</summary>
    public static readonly DateTimeOffset Start = new(2026, 11, 17, 9, 0, 0, TimeSpan.Zero);

    public static ConsumablesService Create(
        IDispatchingService? dispatching = null,
        ITransferDesk? transfers = null,
        IStationGateway? stations = null,
        IUpstreamGateway? upstream = null,
        IEventPublisher? publisher = null,
        TimeProvider? time = null,
        IConsumablesPersistence? persistence = null,
        IConsumableHistoryStore? history = null,
        IDeviceRegistry? deviceRegistry = null,
        IStationRegistry? stationRegistry = null,
        IDiscardedConsumableStore? discarded = null) =>
        new(
            dispatching ?? new NoDispatching(),
            transfers ?? new RecordingTransferDesk(),
            stations ?? new RecordingStations(),
            upstream ?? new IgnoringReplenishment(),
            publisher ?? new IgnoringPublisher(),
            time ?? new FakeTimeProvider(Start),
            persistence,
            history,
            deviceRegistry,
            stationRegistry,
            discarded);
}
