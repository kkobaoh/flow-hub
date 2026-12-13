using FlowHub.Api.Database;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using Microsoft.EntityFrameworkCore;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment;

namespace FlowHub.IntegrationTests;

/// <summary>
/// 消耗品の管理の DB を、ローカルの PostgreSQL で確かめる（マイグレーションを当て、保存して読み直す）。
/// </summary>
public class ConsumablesDatabaseTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly VarietyId VarietyA = new("A");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 構成とストッカーの設定と入庫の予定を保存し読み直せる()
    {
        var options = LocalPostgres.Options();
        await LocalPostgres.DropSchemaAsync(options, ConsumablesDatabase.Schema, Token);

        var store = await OpenAsync(options);
        await store.AddProcessTypeAsync(Process, Token);
        await store.AddPlateTypeAsync(new PlateTypeSettings(new PlateTypeId("PL"), 4), Token);
        await store.AddKindAsync(new ConsumableKindSettings(ConsumableKind.DicingBlade, Process, new PlateCarriage(new PlateTypeId("PL"))), Token);
        await store.AddKindAsync(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("X"), 2)), Token);
        await store.AddVarietyAsync(VarietyA, ConsumableKind.GrinderWheel, Token);
        await store.AddVarietyAsync(new VarietyId("C"), ConsumableKind.DicingBlade, Token);
        await Devices.AddAsync(new DeviceRegistration(Device, new PanelId("D"), new DeviceKind("K")), new HashSet<PanelId> { new("D") }, Token);
        await store.AddDeviceAsync(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [2, 3], PlatePlaces: 2) { SlotRanks = new Dictionary<SlotRef, int> { [new SlotRef(1, 2)] = 1 } }, Token);
        await Devices.AddAsync(new StationRegistration(new StationSerialNumber("S1"), new PanelId("S")), new HashSet<PanelId> { new("S") }, Token);
        await store.AddStationAsync(new StationLayout(new StationSerialNumber("S1"), new PanelId("S"), [ConsumableKind.GrinderWheel]), Token);
        var places = new Dictionary<int, PlatePlaceSetting>
        {
            [2] = new(new Dictionary<VarietyId, int> { [new VarietyId("C")] = 3 }) { Priority = DevicePriority.Rank(2) },
        };
        store.SaveStockerSetting(Device, new Dictionary<VarietyId, int> { [VarietyA] = 2 }, new Dictionary<VarietyId, DevicePriority> { [VarietyA] = DevicePriority.Rank(1) }, places);
        store.AddExpectedArrival(new ConsumableId("C-1"), VarietyA);

        var configuration = await (await OpenAsync(options)).LoadAsync(Token);

        Assert.Equal([Process], configuration.ProcessTypes);
        Assert.Equal([new PlateTypeSettings(new PlateTypeId("PL"), 4)], configuration.PlateTypes);
        Assert.Equal(
            [
                new ConsumableKindSettings(ConsumableKind.DicingBlade, Process, new PlateCarriage(new PlateTypeId("PL"))),
                new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("X"), 2)),
            ],
            configuration.Kinds);
        Assert.Equal([new VarietyConfiguration(VarietyA, ConsumableKind.GrinderWheel), new VarietyConfiguration(new VarietyId("C"), ConsumableKind.DicingBlade)], configuration.Varieties);
        Assert.Equal([2, 3], Assert.Single(configuration.Devices).SlotsPerStocker);
        Assert.Equal(2, Assert.Single(configuration.Devices).PlatePlaces);
        Assert.Equal(places, Assert.Single(configuration.StockerSettings).Places);
        Assert.Equal(new Dictionary<SlotRef, int> { [new SlotRef(1, 2)] = 1 }, Assert.Single(configuration.Devices).SlotRanks);
        Assert.Equal(new Dictionary<VarietyId, int> { [VarietyA] = 2 }, Assert.Single(configuration.StockerSettings).Counts);
        Assert.Equal(new Dictionary<VarietyId, DevicePriority> { [VarietyA] = DevicePriority.Rank(1) }, Assert.Single(configuration.StockerSettings).Priorities);
        Assert.Equal([new ExpectedArrival(new ConsumableId("C-1"), VarietyA)], configuration.ExpectedArrivals);
    }

    [Fact]
    public async Task これまでの動きを残して新しい順に読み古い記録を消せる()
    {
        var options = LocalPostgres.Options();
        await LocalPostgres.DropSchemaAsync(options, ConsumablesDatabase.Schema, Token);
        var c1 = new ConsumableId("C-1");
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var store = await OpenAsync(options);
        store.Append(
        [
            new ConsumableHistoryEntry(c1, start, new Moved(new OutsideSystem(), new InSystem(new AtStation(new StationSerialNumber("S1"))))),
            new ConsumableHistoryEntry(c1, start.AddDays(2), new Designated(new OperatorName("alice"), Device)),
        ]);
        var page = (await OpenAsync(options)).Read(c1, skip: 0, take: 1);
        store.DeleteOlderThan(start.AddDays(1));
        var remaining = store.Read(c1, skip: 0, take: 10);

        Assert.Equal(new Designated(new OperatorName("alice"), Device), Assert.Single(page.Entries).Change);
        Assert.True(page.HasMore);
        Assert.Equal(start.AddDays(2), Assert.Single(remaining.Entries).At);
    }

    /// <summary>装置の登録（Equipment）。テストの間、同じ登録を使う（装置の受け渡しパネルは、ここから読む）。</summary>
    private static readonly IEquipmentRegistry Devices = InMemoryEquipment.Create();

    private static Task<IConsumablesStore> OpenAsync(DatabaseOptions options) =>
        ConsumablesDatabase.OpenAsync(
            builder => Databases.Configure(builder, options, ConsumablesDatabase.Schema),
            (context, cancellationToken) => Databases.InitializeAsync(context, options, cancellationToken),
            Devices,
            Token);
}
