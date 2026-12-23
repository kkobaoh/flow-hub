using FlowHub.Consumables.Application;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 消耗品の管理の DB（装置、ステーション、加工の種類、品種、ストッカーの設定、入庫の予定）のテスト。メモリ上の SQLite を使う。
/// </summary>
public sealed class ConsumablesStoreTests : IDisposable
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly VarietyId VarietyB = new("B");

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    /// <summary>装置の登録（Equipment）。DB を開き直しても、同じ登録を使う（装置の受け渡しパネルは、ここから読む）。</summary>
    private readonly IEquipmentRegistry _devices = InMemoryEquipment.Create();

    public ConsumablesStoreTests() => _connection.Open();

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static readonly DateTimeOffset FixedNow = new(2026, 11, 18, 9, 0, 0, TimeSpan.Zero);

    /// <summary>同じ接続を使うので、開き直すと「次に起動したとき」と同じになる。</summary>
    private Task<IConsumablesStore> OpenAsync() =>
        ConsumablesDatabase.OpenAsync(
            builder => builder.UseSqlite(_connection),
            (context, cancellationToken) => context.Database.EnsureCreatedAsync(cancellationToken),
            _devices,
            Token);

    /// <summary>装置を、装置の登録に入れてから、消耗品の設定（ストッカー、置き場所）を保存する。</summary>
    private async Task AddDeviceAsync(IConsumablesStore store, DeviceLayout layout)
    {
        Assert.Equal(RegistrationResult.Saved, await _devices.AddAsync(new DeviceRegistration(layout.Id, layout.TransferPanel, new DeviceKind("K")), new HashSet<PanelId> { layout.TransferPanel }, Token));
        await store.AddDeviceAsync(layout, Token);
    }

    /// <summary>装置 D1（ストッカー2つ、スロット 2 と 3）、ステーション S1、加工の種類 P、グラインダーホイール（P、キャリア X、2個）、品種 A と B（グラインダーホイール）を登録する。</summary>
    private async Task AddBasicsAsync(IConsumablesStore store)
    {
        await store.AddProcessTypeAsync(Process, Token);
        await store.AddKindAsync(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("X"), 2)), Token);
        await store.AddVarietyAsync(VarietyA, ConsumableKind.GrinderWheel, Token);
        await store.AddVarietyAsync(VarietyB, ConsumableKind.GrinderWheel, Token);
        await AddDeviceAsync(store, new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [2, 3]) { SlotRanks = new Dictionary<SlotRef, int> { [new SlotRef(2, 3)] = 1 } });
        Assert.Equal(RegistrationResult.Saved, await _devices.AddAsync(new StationRegistration(Station, new PanelId("S")), new HashSet<PanelId> { new("S") }, Token));
        await store.AddStationAsync(new StationLayout(Station, new PanelId("S"), [ConsumableKind.GrinderWheel]), Token);
    }

    [Fact]
    public async Task 束で渡した書き込みは1つのトランザクションで残り途中で失敗したらどれも残らない()
    {
        var store = await OpenAsync();
        var first = new ProcessTypeId("first");
        var second = new ProcessTypeId("second");

        Assert.Throws<InvalidOperationException>(() => store.SaveTogether(() =>
        {
            store.SaveProcessType(first);
            throw new InvalidOperationException("2つめを残せない");
        }));
        Assert.Empty((await (await OpenAsync()).LoadAsync(Token)).ProcessTypes); // 1つめも残らない

        store.SaveTogether(() =>
        {
            store.SaveProcessType(first);
            store.SaveProcessType(second);
            store.DeleteProcessType(first); // 同じ束の中で、残したものを消せる
        });
        Assert.Equal([second], (await (await OpenAsync()).LoadAsync(Token)).ProcessTypes);
    }

    [Fact]
    public async Task これまでの動きをどの種類も残して開き直しても新しい順に読める()
    {
        var c1 = new ConsumableId("C-1");
        var by = new OperatorName("alice");
        var at = new DateTimeOffset(2026, 11, 18, 9, 0, 0, TimeSpan.FromHours(9));
        HistoryChange[] changes =
        [
            new Moved(new OutsideSystem(), new InSystem(new AtStation(Station))),
            new Moved(new InSystem(new OnAgv(new TransportId(7))), new InSystem(new AtTransferUnit(Device, SlotHint.At(new SlotRef(1, 2))))),
            new Moved(new InSystem(new InStocker(Device, new SlotRef(2, 1))), new InSystem(new InProcessing(Device, ProcessingHome.Unknown))),
            new Moved(new InSystem(new AtStation(Station)), new DiscardedFrom(Station)),
            new Moved(new InSystem(new LostInSlot(Device, new SlotRef(1, 1))), new InSystem(new LostLocation())),
            new ConditionChanged(ConsumableCondition.New, ConsumableCondition.Used),
            new SlotPlanned(Device, new SlotRef(1, 2)),
            new CheckRaised(NeedsCheckReason.IdMismatch),
            new CheckResolved(),
            new ManuallyRegistered(by, VarietyA, ConsumableCondition.New, new AtStation(Station)),
            new ManuallyEdited(by, VarietyB, ConsumableCondition.Used, new InStocker(Device, new SlotRef(1, 1))),
            new ManuallyDeleted(by),
            new CorrectedAtStation(by, VarietyA, ConsumableCondition.New),
            new Designated(by, Device),
            new DesignationCanceled(by, Device),
            new ShipmentRequested(by),
            new ShipmentCanceled(by),
        ];
        (await OpenAsync()).Append([.. changes.Select(change => new ConsumableHistoryEntry(c1, at, change))]);
        (await OpenAsync()).Append([new ConsumableHistoryEntry(new ConsumableId("C-2"), at, new CheckResolved())]);

        var page = (await OpenAsync()).Read(c1, skip: 0, take: 100);

        Assert.Equal([.. changes.Reverse()], page.Entries.Select(e => e.Change));
        Assert.All(page.Entries, e => Assert.Equal((c1, at), (e.Consumable, e.At)));
        Assert.False(page.HasMore);
    }

    [Fact]
    public async Task 廃棄した記録は開き直しても読め置き換えと消すことと期間で消すことができる()
    {
        var at = new DateTimeOffset(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
        var known = new DiscardedConsumable(new ConsumableId("C-1"), ConsumableVariety.Of(VarietyA), StoredKind.Of(ConsumableKind.GrinderWheel), ConsumableCondition.Used, Station, at);
        var unknown = new DiscardedConsumable(new ConsumableId("C-2"), ConsumableVariety.Unknown, StoredKind.Unknown, ConsumableCondition.New, Station, at.AddDays(-1));
        var store = await OpenAsync();
        store.SaveDiscarded(known with { At = at.AddDays(-2) });
        store.SaveDiscarded(known); // 同じ ID は置き換える
        store.SaveDiscarded(unknown);

        var reopened = await OpenAsync();
        Assert.True(reopened.TryFindDiscarded(known.Id, out var first));
        Assert.Equal(known, first);
        Assert.True(reopened.TryFindDiscarded(unknown.Id, out var second));
        Assert.Equal(unknown, second);
        Assert.Empty((await reopened.LoadAsync(Token)).Consumables); // 在庫の記録としては戻さない

        reopened.DeleteDiscardedOlderThan(at); // ちょうどの日時は残す
        Assert.True(reopened.TryFindDiscarded(known.Id, out _));
        Assert.False(reopened.TryFindDiscarded(unknown.Id, out _));

        reopened.DeleteDiscarded(known.Id);
        reopened.DeleteDiscarded(known.Id); // なければ何もしない
        Assert.False(reopened.TryFindDiscarded(known.Id, out _));
    }

    [Fact]
    public async Task これまでの動きは読み飛ばしと件数で区切りまだ古いものがあるかを返し古い記録を消せる()
    {
        var c1 = new ConsumableId("C-1");
        var store = await OpenAsync();
        var start = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        store.Append([.. Enumerable.Range(0, 5).Select(day => new ConsumableHistoryEntry(c1, start.AddDays(day), new SlotPlanned(Device, new SlotRef(1, day + 1))))]);

        var first = store.Read(c1, skip: 0, take: 2);
        var last = store.Read(c1, skip: 4, take: 2);
        store.DeleteOlderThan(start.AddDays(3));
        var remaining = store.Read(c1, skip: 0, take: 10);

        Assert.Equal([5, 4], first.Entries.Select(e => ((SlotPlanned)e.Change).Slot.Slot));
        Assert.True(first.HasMore);
        Assert.Equal([1], last.Entries.Select(e => ((SlotPlanned)e.Change).Slot.Slot));
        Assert.False(last.HasMore);
        Assert.Equal([5, 4], remaining.Entries.Select(e => ((SlotPlanned)e.Change).Slot.Slot));
    }

    /// <summary>保存してある構成を読み込んだ、消耗品の管理。</summary>
    private ConsumablesService ServiceFrom(ConsumablesConfiguration configuration, IConsumablesStore store)
    {
        var service = ConsumablesFixture.Create(time: new FakeTimeProvider(FixedNow), persistence: store, deviceRegistry: _devices, stationRegistry: _devices);
        service.LoadConfiguration(configuration);
        return service;
    }

    // ---- 構成のデータ ----

    [Fact]
    public async Task 登録した構成を次に開いたときに読む()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);

        var configuration = await (await OpenAsync()).LoadAsync(Token);

        var device = Assert.Single(configuration.Devices);
        Assert.Equal((Device, new PanelId("D")), (device.Id, device.TransferPanel));
        Assert.Equal([2, 3], device.SlotsPerStocker);
        Assert.Equal(new Dictionary<SlotRef, int> { [new SlotRef(2, 3)] = 1 }, device.SlotRanks);
        Assert.Equal([new StationLayout(Station, new PanelId("S"), [ConsumableKind.GrinderWheel])], configuration.Stations);
        Assert.Equal([Process], configuration.ProcessTypes);
        Assert.Equal([new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("X"), 2))], configuration.Kinds);
        Assert.Empty(configuration.PlateTypes);
        Assert.Equal([(VarietyA, ConsumableKind.GrinderWheel), (VarietyB, ConsumableKind.GrinderWheel)], configuration.Varieties.Select(v => (v.Variety, v.Kind)));
        Assert.Empty(configuration.StockerSettings);
        Assert.Empty(configuration.ExpectedArrivals);
    }

    [Fact]
    public async Task 何も登録していなければ空()
    {
        var store = await OpenAsync();

        Assert.True(await store.IsEmptyAsync(Token));
    }

    [Fact]
    public async Task 登録されていない加工の種類やプレートの種類では消耗品の種類の設定を登録できない()
    {
        var store = await OpenAsync();
        await store.AddProcessTypeAsync(Process, Token);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.AddKindAsync(new ConsumableKindSettings(ConsumableKind.GrinderWheel, new ProcessTypeId("Q"), new CarrierCarriage(new CarrierTypeId("X"), 1)), Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.AddKindAsync(new ConsumableKindSettings(ConsumableKind.DicingBlade, Process, new PlateCarriage(new PlateTypeId("PL"))), Token));
    }

    [Fact]
    public async Task 消耗品の種類の設定のない品種は登録できない()
    {
        var store = await OpenAsync();

        await Assert.ThrowsAsync<DbUpdateException>(() => store.AddVarietyAsync(VarietyA, ConsumableKind.GrinderWheel, Token));
    }

    // ---- ストッカーの設定 ----

    [Fact]
    public async Task ストッカーの設定を変えたら保存し次に開いたときも同じ設定で判断する()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            await service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 2, [VarietyB] = 0 }, Token);
        }

        var reopened = await OpenAsync();
        using var restarted = ServiceFrom(await reopened.LoadAsync(Token), reopened);

        var setting = Assert.Single((await reopened.LoadAsync(Token)).StockerSettings);
        Assert.Equal(Device, setting.Device);
        Assert.Equal(new Dictionary<VarietyId, int> { [VarietyA] = 2, [VarietyB] = 0 }, setting.Counts);
        Assert.Equal(new Dictionary<VarietyId, int> { [VarietyA] = 2 }, restarted.EvaluateDevice(Device).Shortages);
    }

    [Fact]
    public async Task プレートの置き場所の枚数と置き場所ごとの設定を保存し次に開いたときに戻し品種を消すとその行も消える()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        var plate = new PlateTypeId("PL");
        var dicingBlade = new VarietyId("C");
        var dicingBlade2 = new VarietyId("C2");
        var places = new Dictionary<int, PlatePlaceSetting>
        {
            [1] = new(new Dictionary<VarietyId, int> { [dicingBlade] = 2, [dicingBlade2] = 1 }) { Priority = DevicePriority.Rank(2) },
            [3] = new(new Dictionary<VarietyId, int> { [dicingBlade] = 4 }),
        };
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            Assert.Equal(ConfigurationChangeResult.Saved, await service.AddPlateTypeAsync(new PlateTypeSettings(plate, 5), Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.UpdateKindAsync(new ConsumableKindSettings(ConsumableKind.DicingBlade, Process, new PlateCarriage(plate)), Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.AddVarietyAsync(dicingBlade, ConsumableKind.DicingBlade, Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.AddVarietyAsync(dicingBlade2, ConsumableKind.DicingBlade, Token));
            Assert.Equal(
                ConfigurationChangeResult.Saved,
                await service.UpdateDeviceAsync(new DeviceLayout(Device, new PanelId("D"), [2, 3], PlatePlaces: 3), new HashSet<PanelId> { new("D") }, Token));
            Assert.Equal(
                StockerSettingResult.Saved,
                await service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, new Dictionary<VarietyId, DevicePriority>(), places, Token));
        }

        var configuration = await (await OpenAsync()).LoadAsync(Token);
        Assert.Equal(3, Assert.Single(configuration.Devices).PlatePlaces);
        var setting = Assert.Single(configuration.StockerSettings);
        Assert.Equal(new Dictionary<VarietyId, int> { [VarietyA] = 1 }, setting.Counts);
        Assert.Equal(places, setting.Places);

        using (var service = ServiceFrom(configuration, store))
        {
            await service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int>(), new Dictionary<VarietyId, DevicePriority>(),
                new Dictionary<int, PlatePlaceSetting> { [1] = new(new Dictionary<VarietyId, int> { [dicingBlade] = 2, [dicingBlade2] = 0 }) }, Token);
            Assert.Equal(ConfigurationChangeResult.Saved, await service.DeleteVarietyAsync(dicingBlade2, Token));
        }

        var after = Assert.Single((await (await OpenAsync()).LoadAsync(Token)).StockerSettings).Places;
        Assert.Equal(new Dictionary<int, PlatePlaceSetting> { [1] = new(new Dictionary<VarietyId, int> { [dicingBlade] = 2 }) }, after);
    }

    [Fact]
    public async Task ストッカーの設定の装置ごとの優先度も保存し次に開いたときに戻す()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            await service.SetStockerSettingAsync(
                Device,
                new Dictionary<VarietyId, int> { [VarietyA] = 2, [VarietyB] = 1 },
                new Dictionary<VarietyId, DevicePriority> { [VarietyA] = DevicePriority.Rank(3) },
                Token);
        }

        var reopened = await OpenAsync();
        var setting = Assert.Single((await reopened.LoadAsync(Token)).StockerSettings);
        using var restarted = ServiceFrom(await reopened.LoadAsync(Token), reopened);

        Assert.Equal(new Dictionary<VarietyId, DevicePriority> { [VarietyA] = DevicePriority.Rank(3) }, setting.Priorities);
        Assert.Equal(DevicePriority.Rank(3), restarted.PriorityOf(Device, VarietyA));
        Assert.Equal(DevicePriority.Unranked, restarted.PriorityOf(Device, VarietyB));
    }

    [Fact]
    public async Task ストッカーの設定を変え直したら置き換わる()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        using var service = ServiceFrom(await store.LoadAsync(Token), store);
        await service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 2 }, Token);

        await service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyB] = 1 }, Token);

        var setting = Assert.Single((await (await OpenAsync()).LoadAsync(Token)).StockerSettings);
        Assert.Equal(new Dictionary<VarietyId, int> { [VarietyB] = 1 }, setting.Counts);
    }

    [Fact]
    public async Task 空の設定も設定ありとして残る()
    {
        // 空の設定は、まだ設定していないのとは違う（ストッカーにある新品は、すべて設定にない品種になる）
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            await service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int>(), Token);
        }

        var setting = Assert.Single((await (await OpenAsync()).LoadAsync(Token)).StockerSettings);

        Assert.Equal(Device, setting.Device);
        Assert.Empty(setting.Counts);
    }

    // ---- 入庫の予定 ----

    [Fact]
    public async Task 入庫の予定を保存し次に開いたときもその品種で入庫できる()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            service.RegisterExpectedArrival(new ConsumableId("C-1"), VarietyA);
        }

        var reopened = await OpenAsync();
        using var restarted = ServiceFrom(await reopened.LoadAsync(Token), reopened);
        await restarted.ReportReadAtStationAsync(Station, new ConsumableId("C-1"), Token);

        Assert.Equal(VarietyA, restarted.GetConsumable(new ConsumableId("C-1")).Variety);
    }

    [Fact]
    public async Task 入庫したら入庫の予定を消す()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        using var service = ServiceFrom(await store.LoadAsync(Token), store);
        service.RegisterExpectedArrival(new ConsumableId("C-1"), VarietyA);

        await service.ReportReadAtStationAsync(Station, new ConsumableId("C-1"), Token);

        Assert.Empty((await (await OpenAsync()).LoadAsync(Token)).ExpectedArrivals);
    }

    [Fact]
    public async Task 読み込んだ構成は保存し直さない()
    {
        // 入庫の予定を読み込むときに、もう一度保存しようとすると二重になって失敗する
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            service.RegisterExpectedArrival(new ConsumableId("C-1"), VarietyA);
        }

        var reopened = await OpenAsync();
        using var restarted = ServiceFrom(await reopened.LoadAsync(Token), reopened);

        Assert.Equal([(new ConsumableId("C-1"), VarietyA)], (await reopened.LoadAsync(Token)).ExpectedArrivals.Select(e => (e.Consumable, e.Variety)));
    }

    [Fact]
    public async Task 段取り替えのエラーは再起動しても残り設定を変えるか次のリクエストが通るか装置を消すと消える()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        var unknown = new VarietyId("Z"); // 品種として登録していない品種でも、エラーとして残す
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            await service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, Token);
            await service.ReportSetupRequestedAsync(Device, VarietyB, Token);
            await service.ReportSetupRequestedAsync(Device, unknown, Token);
        }

        // 再起動しても残る（現場の知らせは DB に残す）
        using (var service = ServiceFrom(await (await OpenAsync()).LoadAsync(Token), await OpenAsync()))
        {
            Assert.Equal([VarietyB, unknown], Assert.Single(service.ReadStatuses().Devices).SetupErrors);
            await service.ReportSetupRequestedAsync(Device, VarietyA, Token); // 通った
        }

        using (var service = ServiceFrom(await (await OpenAsync()).LoadAsync(Token), await OpenAsync()))
        {
            Assert.Empty(Assert.Single(service.ReadStatuses().Devices).SetupErrors);
            await service.ReportSetupRequestedAsync(Device, VarietyB, Token);
            await service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1, [VarietyB] = 1 }, Token); // 設定を変えた
        }

        using (var service = ServiceFrom(await (await OpenAsync()).LoadAsync(Token), await OpenAsync()))
        {
            Assert.Empty(Assert.Single(service.ReadStatuses().Devices).SetupErrors);
            await service.ReportSetupRequestedAsync(Device, unknown, Token);
            Assert.Equal(ConfigurationChangeResult.Saved, await service.DeleteDeviceAsync(Device, Token)); // 装置を消した
        }

        Assert.Empty((await (await OpenAsync()).LoadAsync(Token)).SetupErrors);
    }

    [Fact]
    public async Task 画面から変えた装置とステーションを保存し次に開いたときも同じ構成になる()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        var panels = new HashSet<PanelId> { new("D"), new("S"), new("D2"), new("S2") };
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            await service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 1 }, Token);
            Assert.Equal(ConfigurationChangeResult.Saved, await service.AddDeviceAsync(new DeviceLayout(new DeviceSerialNumber("D2"), new PanelId("D2"), [4]), new DeviceKind("K"), panels, Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.UpdateDeviceAsync(new DeviceLayout(new DeviceSerialNumber("D2"), new PanelId("D2"), [1, 2]), panels, Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.DeleteDeviceAsync(Device, Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.UpdateStationAsync(new StationLayout(Station, new PanelId("S2"), [ConsumableKind.GrinderWheel]), panels, Token));
        }

        var configuration = await (await OpenAsync()).LoadAsync(Token);

        var device = Assert.Single(configuration.Devices);
        Assert.Equal((new DeviceSerialNumber("D2"), new PanelId("D2")), (device.Id, device.TransferPanel));
        Assert.Equal([1, 2], device.SlotsPerStocker);
        Assert.Empty(configuration.StockerSettings); // 消した装置のストッカーの設定も消える
        Assert.Equal([new StationLayout(Station, new PanelId("S2"), [ConsumableKind.GrinderWheel])], configuration.Stations);

        using (var service = ServiceFrom(configuration, await OpenAsync()))
        {
            Assert.Equal(ConfigurationChangeResult.Saved, await service.DeleteStationAsync(Station, Token));
        }

        Assert.Empty((await (await OpenAsync()).LoadAsync(Token)).Stations);
    }

    [Fact]
    public async Task 画面から変えた加工の種類と消耗品の種類とプレートの種類と品種を保存し次に開いたときも同じ構成になる()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        var other = new ProcessTypeId("Q");
        var plate = new PlateTypeId("PL");
        var dicingBlade = new ConsumableKindSettings(ConsumableKind.DicingBlade, other, new PlateCarriage(plate));
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            Assert.Equal(ConfigurationChangeResult.Saved, await service.AddProcessTypeAsync(other, Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.AddProcessTypeAsync(new ProcessTypeId("R"), Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.DeleteProcessTypeAsync(new ProcessTypeId("R"), Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.AddPlateTypeAsync(new PlateTypeSettings(plate, 3), Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.UpdatePlateTypeAsync(new PlateTypeSettings(plate, 5), Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.AddPlateTypeAsync(new PlateTypeSettings(new PlateTypeId("PL2"), 1), Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.DeletePlateTypeAsync(new PlateTypeId("PL2"), Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.UpdateKindAsync(dicingBlade, Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.UpdateKindAsync(
                new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("Z"), 4)), Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.AddVarietyAsync(new VarietyId("C"), ConsumableKind.DicingBlade, Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.UpdateVarietyAsync(VarietyB, ConsumableKind.DicingBlade, Token));
        }

        var configuration = await (await OpenAsync()).LoadAsync(Token);

        Assert.Equal([Process, other], configuration.ProcessTypes);
        Assert.Equal([new PlateTypeSettings(plate, 5)], configuration.PlateTypes);
        Assert.Equal(
            [dicingBlade, new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("Z"), 4))],
            configuration.Kinds);
        Assert.Equal(
            [(VarietyA, ConsumableKind.GrinderWheel), (VarietyB, ConsumableKind.DicingBlade), (new VarietyId("C"), ConsumableKind.DicingBlade)],
            configuration.Varieties.Select(v => (v.Variety, v.Kind)));
    }

    [Fact]
    public async Task プレートを運ぶキャリアの種類と空のプレートの枚数を保存し次に開いたときに戻す()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        await store.AddPlateTypeAsync(new PlateTypeSettings(new PlateTypeId("PL"), 5), Token);
        Assert.Equal(PlateCarrier.NotSet, (await store.LoadAsync(Token)).PlateCarrier);

        store.SavePlateCarrier(new CarrierTypeId("plate-carrier"));
        store.SaveEmptyPlates(Station, new PlateTypeId("PL"), 3, EmptyPlatesReportNumber.From(4));
        store.SaveEmptyPlates(Station, new PlateTypeId("PL"), 2, EmptyPlatesReportNumber.From(5));

        var configuration = await (await OpenAsync()).LoadAsync(Token);
        Assert.Equal(PlateCarrier.Of(new CarrierTypeId("plate-carrier")), configuration.PlateCarrier);
        Assert.Equal(StationSelectionRule.Nearest, configuration.StationSelection);
        Assert.Equal([new EmptyPlatesConfiguration(Station, new PlateTypeId("PL"), 2)], configuration.EmptyPlates);
        Assert.Equal([new EmptyPlatesReportNumberConfiguration(Station, 5)], configuration.EmptyPlatesReportNumbers);

        // 再起動しても、受け入れた番号以下の知らせは捨てる
        using var service = ServiceFrom(configuration, store);
        Assert.Equal(EmptyPlatesReportResult.Stale, await service.ReportEmptyPlatesAsync(Station, new PlateTypeId("PL"), 9, EmptyPlatesReportNumber.From(5), Token));
        Assert.Equal(2, service.EmptyPlates(Station, new PlateTypeId("PL")));
    }

    [Fact]
    public async Task 振り直しの印を受け入れたら覚えていた番号を消す()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        await store.AddPlateTypeAsync(new PlateTypeSettings(new PlateTypeId("PL"), 5), Token);
        store.SaveEmptyPlates(Station, new PlateTypeId("PL"), 3, EmptyPlatesReportNumber.From(4));

        store.SaveEmptyPlates(Station, new PlateTypeId("PL"), 1, EmptyPlatesReportNumber.Restart);

        var configuration = await (await OpenAsync()).LoadAsync(Token);
        Assert.Equal([new EmptyPlatesConfiguration(Station, new PlateTypeId("PL"), 1)], configuration.EmptyPlates);
        Assert.Empty(configuration.EmptyPlatesReportNumbers);
    }

    [Fact]
    public async Task 頼んだプレートを保存し次に開いたら戻して応答待ちを頼んだ時刻から数え続ける()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        await store.AddPlateTypeAsync(new PlateTypeSettings(new PlateTypeId("PL"), 5), Token);
        var requestedAt = new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
        var record = new PlateRequestRecord(
            new PlateRequestId(7), Device, 2, Station, new PlateTypeId("PL"), [new PlaceCount(VarietyA, 2), new PlaceCount(VarietyB, 1)], [new ConsumableId("C-1")],
            requestedAt, PlateRequestStage.Requested, [], UnansweredNoticed: false);
        store.SavePlateRequest(record);
        store.SavePlateRequest(record with { Id = new PlateRequestId(8), Place = 3, Stage = PlateRequestStage.Made, Made = [new ConsumableId("C-1"), new ConsumableId("C-2")], Priority = DevicePriority.Rank(2), NeededBy = requestedAt.AddMinutes(-3), Delivery = PlateDelivery.By(new TransportId(5)) });
        store.SavePlateRequest(record with { Id = new PlateRequestId(9) });
        store.DeletePlateRequest(new PlateRequestId(9));
        store.SavePlacedPlate(Device, 1, new PlateTypeId("PL"));
        store.SavePlacedPlate(Device, 2, new PlateTypeId("PL"));
        store.DeletePlacedPlate(Device, 2);

        var configuration = await (await OpenAsync()).LoadAsync(Token);
        Assert.Equal(
            [record, record with { Id = new PlateRequestId(8), Place = 3, Stage = PlateRequestStage.Made, Made = [new ConsumableId("C-1"), new ConsumableId("C-2")], Priority = DevicePriority.Rank(2), NeededBy = requestedAt.AddMinutes(-3), Delivery = PlateDelivery.By(new TransportId(5)) }],
            configuration.PlateRequests);
        Assert.Equal([new PlacedPlateConfiguration(Device, 1, new PlateTypeId("PL"))], configuration.PlacedPlates);

        var time = new FakeTimeProvider(requestedAt.AddMinutes(4));
        var events = new RecordingPublisher();
        using var service = ConsumablesFixture.Create(publisher: events, time: time, persistence: store, deviceRegistry: _devices, stationRegistry: _devices);
        service.LoadConfiguration(configuration);
        time.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(new PlateRequestId(7), Assert.Single(events.Published.OfType<PlateRequestUnanswered>()).Request);
    }

    [Fact]
    public async Task 再起動したとき積む前のプレートの頼みは搬送を頼んでいないに戻し積んだプレートは頼みを終えて返す()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        await store.AddPlateTypeAsync(new PlateTypeSettings(new PlateTypeId("PL"), 5), Token);
        ConsumableId c1 = new("C-1"), c2 = new("C-2");
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            service.RegisterConsumable(c1, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
            service.RegisterConsumable(c2, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new OnAgv(new TransportId(6)));
        }

        var requestedAt = new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);
        var notLoaded = new PlateRequestRecord(
            new PlateRequestId(7), Device, 2, Station, new PlateTypeId("PL"), [new PlaceCount(VarietyA, 1)], [],
            requestedAt, PlateRequestStage.Made, [c1], UnansweredNoticed: false) { Delivery = PlateDelivery.By(new TransportId(5)) };
        var loaded = notLoaded with { Id = new PlateRequestId(8), Place = 3, Made = [c2], Delivery = PlateDelivery.By(new TransportId(6)) };
        store.SavePlateRequest(notLoaded);
        store.SavePlateRequest(loaded);

        var reopened = await OpenAsync();
        using (var restarted = ConsumablesFixture.Create(time: new FakeTimeProvider(FixedNow), persistence: reopened, deviceRegistry: _devices, stationRegistry: _devices))
        {
            Assert.Equal([c2], restarted.LoadConfiguration(await reopened.LoadAsync(Token)));

            Assert.Equal(PlateDelivery.NotRequested, restarted.PlateRequest(new PlateRequestId(7))?.Delivery); // 頼み直す
            Assert.Null(restarted.PlateRequest(new PlateRequestId(8))); // 頼みを終えた
            Assert.Equal([loaded], restarted.PlatesLostOnRestart);
            Assert.Equal(new LostLocation(), restarted.GetConsumable(c2).Location);
        }

        var again = await (await OpenAsync()).LoadAsync(Token);
        Assert.Equal([notLoaded with { Delivery = PlateDelivery.NotRequested }], again.PlateRequests);
    }

    [Fact]
    public async Task 再起動したとき頼みを終えたプレートの置き場所は確かめてくださいにして残し次に開いたときも戻す()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        await store.AddPlateTypeAsync(new PlateTypeSettings(new PlateTypeId("PL"), 5), Token);
        var plated = new DeviceSerialNumber("DP0001");
        await AddDeviceAsync(store, new DeviceLayout(plated, new PanelId("DP"), [], PlatePlaces: 3));
        var c2 = new ConsumableId("C-2");
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            service.RegisterConsumable(c2, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new OnAgv(new TransportId(6)));
        }

        var loaded = new PlateRequestRecord(
            new PlateRequestId(8), plated, 3, Station, new PlateTypeId("PL"), [new PlaceCount(VarietyA, 1)], [],
            new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero), PlateRequestStage.Made, [c2], UnansweredNoticed: false) { Delivery = PlateDelivery.By(new TransportId(6)) };
        store.SavePlateRequest(loaded);

        var reopened = await OpenAsync();
        using (var restarted = ConsumablesFixture.Create(time: new FakeTimeProvider(FixedNow), persistence: reopened, deviceRegistry: _devices, stationRegistry: _devices))
        {
            restarted.LoadConfiguration(await reopened.LoadAsync(Token));
            Assert.True(restarted.ReadStatuses().Devices.Single(d => d.Device == plated).PlatePlaces.Single(p => p.Place == 3).NeedsCheck);
        }

        var again = await (await OpenAsync()).LoadAsync(Token);
        Assert.Equal([new PlatePlaceToCheckConfiguration(plated, 3)], again.PlatePlacesToCheck);
        using var third = ServiceFrom(again, await OpenAsync());
        Assert.True(third.ReadStatuses().Devices.Single(d => d.Device == plated).PlatePlaces.Single(p => p.Place == 3).NeedsCheck);
    }

    [Fact]
    public async Task 確かめてくださいの置き場所を保存し解いたら消す()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        store.SavePlatePlaceToCheck(Device, 1);
        store.SavePlatePlaceToCheck(Device, 1); // 2回でもよい
        store.SavePlatePlaceToCheck(Device, 2);
        store.DeletePlatePlaceToCheck(Device, 2);
        store.DeletePlatePlaceToCheck(Device, 4); // なくてもよい

        var configuration = await (await OpenAsync()).LoadAsync(Token);
        Assert.Equal([new PlatePlaceToCheckConfiguration(Device, 1)], configuration.PlatePlacesToCheck);
    }

    [Fact]
    public async Task 回収の決定と作れないと応答したステーションと置き場所の必要時刻を保存し次に開いたときに戻す()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        await store.AddPlateTypeAsync(new PlateTypeSettings(new PlateTypeId("PL"), 5), Token);
        var decidedAt = new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.FromHours(9));
        store.SavePlacedPlate(Device, 1, new PlateTypeId("PL"));
        store.SavePlacedPlate(Device, 2, new PlateTypeId("PL"));
        store.SavePlateRecovery(Device, 1, decidedAt, PlateRecoveryReason.DeviceInstruction);
        store.SavePlateRecovery(Device, 2, decidedAt, PlateRecoveryReason.AllDiscarded);
        store.SavePlateRecovery(Device, 2, decidedAt.AddMinutes(1), PlateRecoveryReason.AllDiscarded); // 置き換える
        store.SavePlateNeededSince(Device, 3, decidedAt.AddMinutes(-5));
        store.SavePlateNeededSince(Device, 4, decidedAt);
        store.DeletePlateNeededSince(Device, 4);
        store.SaveRefusedStation(Station);
        store.SaveRefusedStation(Station); // 2回でもよい

        var configuration = await (await OpenAsync()).LoadAsync(Token);
        Assert.Equal(
            [
                new PlateRecoveryConfiguration(Device, 1, decidedAt, PlateRecoveryReason.DeviceInstruction),
                new PlateRecoveryConfiguration(Device, 2, decidedAt.AddMinutes(1), PlateRecoveryReason.AllDiscarded),
            ],
            configuration.PlateRecoveries);
        Assert.Equal([new PlateNeededSinceConfiguration(Device, 3, decidedAt.AddMinutes(-5))], configuration.PlateNeededSince);
        Assert.Equal([Station], configuration.RefusedStations);

        // 再起動したら、回収の搬送をまた頼む（搬送は残していないので、まだ頼んでいないものとして戻す）
        using var service = ServiceFrom(configuration, store);
        Assert.Equal(
            [(Device, 1, decidedAt, PlateRecoveryReason.DeviceInstruction), (Device, 2, decidedAt.AddMinutes(1), PlateRecoveryReason.AllDiscarded)],
            service.PlatesToRecover().Select(r => (r.Device, r.Place, r.DecidedAt, r.Reason)));

        store.DeletePlateRecovery(Device, 1);
        store.DeleteRefusedStation(Station);
        var after = await (await OpenAsync()).LoadAsync(Token);
        Assert.Equal([2], after.PlateRecoveries.Select(r => r.Place));
        Assert.Empty(after.RefusedStations);
    }

    [Fact]
    public async Task 必要時刻を残していない置き場所は起動した時刻を使うが推測なのでDBには残さない()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        await store.AddPlateTypeAsync(new PlateTypeSettings(new PlateTypeId("PL"), 5), Token);
        await store.AddKindAsync(new ConsumableKindSettings(ConsumableKind.DicingBlade, Process, new PlateCarriage(new PlateTypeId("PL"))), Token);
        await store.AddVarietyAsync(new VarietyId("DA"), ConsumableKind.DicingBlade, Token);
        var plated = new DeviceSerialNumber("DP");
        await AddDeviceAsync(store, new DeviceLayout(plated, new PanelId("DP"), [2], PlatePlaces: 1));
        store.SaveStockerSetting(
            plated,
            new Dictionary<VarietyId, int>(),
            new Dictionary<VarietyId, DevicePriority>(),
            new Dictionary<int, PlatePlaceSetting> { [1] = new(new Dictionary<VarietyId, int> { [new VarietyId("DA")] = 1 }) });

        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            Assert.Single(service.PlateNeeds()); // 起動した時刻から数えて、プレートを頼む
        }

        Assert.Empty((await (await OpenAsync()).LoadAsync(Token)).PlateNeededSince);
    }

    [Fact]
    public async Task 装置の指示で回収すると決めたら保存し再起動しても回収を頼む()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        await store.AddPlateTypeAsync(new PlateTypeSettings(new PlateTypeId("PL"), 5), Token);
        var plated = new DeviceSerialNumber("DP");
        await AddDeviceAsync(store, new DeviceLayout(plated, new PanelId("DP"), [2], PlatePlaces: 2));
        store.SavePlacedPlate(plated, 2, new PlateTypeId("PL"));
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            await service.ReportPlateRecoveryRequestedAsync(plated, 2, Token);
        }

        var reopened = await OpenAsync();
        using var restarted = ServiceFrom(await reopened.LoadAsync(Token), reopened);
        var recovery = Assert.Single(restarted.PlatesToRecover());
        Assert.Equal((plated, 2, PlateRecoveryReason.DeviceInstruction), (recovery.Device, recovery.Place, recovery.Reason));
    }

    // ---- 消耗品（PR-16。もとの未決事項 #9。2026-12-05 に決定） ----

    [Fact]
    public async Task 消耗品と補充待ちと指名と廃棄リクエストと出庫の頼みを保存し再起動したら戻すが予約は残さない()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        ConsumableId A1 = new("A-1"), A2 = new("A-2"), A3 = new("A-3"), B1 = new("B-1"), D1 = new("D-1");
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            service.RegisterConsumable(A1, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
            service.RegisterConsumable(A2, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
            service.RegisterConsumable(A3, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
            service.RegisterConsumable(B1, VarietyB, ConsumableKind.GrinderWheel, ConsumableCondition.Used, new InStocker(Device, new SlotRef(1, 1)));
            service.RegisterConsumable(D1, VarietyB, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtTransferUnit(Device, SlotHint.None));
            service.Designate(Device, A3, new OperatorName("tester"));
            await service.RequestShipmentAsync(A2, new OperatorName("tester"), Token);
            service.ReserveForDelivery(Device, [A1]); // 予約は残さない
            await service.RequestReplenishmentAsync(VarietyA, 2, Token);
            await service.RequestDiscardAsync(Device, B1, Token);
            await service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyB] = 1 }, Token); // 設定のある装置だけ、回収を判断する
        }

        var reopened = await OpenAsync();
        using var restarted = ConsumablesFixture.Create(time: new FakeTimeProvider(FixedNow), persistence: reopened, deviceRegistry: _devices, stationRegistry: _devices);
        var lost = restarted.LoadConfiguration(await reopened.LoadAsync(Token));

        Assert.Empty(lost);
        Assert.Equal([A1], restarted.GetStationStock(VarietyA).Select(s => s.Consumable)); // A-1 の予約は解けた。A-2 は出庫を頼んだ。A-3 は指名した
        Assert.Equal([A3], restarted.GetDesignated(Device, VarietyA));
        Assert.Equal(new AtTransferUnit(Device, SlotHint.None), restarted.GetConsumable(D1).Location); // 受け渡し部のものは、そのまま
        Assert.Equal(ConsumableCondition.Used, restarted.GetConsumable(B1).Condition);
        Assert.Contains(restarted.EvaluateDevice(Device).Recoveries, r => r.Consumable == B1 && r.Reason == RecoveryReason.Discard);
        Assert.Equal(2, Assert.Single(restarted.ReadStatuses().Stations).ReplenishWaiting);
    }

    [Fact]
    public async Task 補充の待ちはじめた時刻は最初に頼んだときのものを残し増やしても変えない()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        var time = new FakeTimeProvider(FixedNow);
        using (var service = ConsumablesFixture.Create(time: time, persistence: store, deviceRegistry: _devices, stationRegistry: _devices))
        {
            service.LoadConfiguration(await store.LoadAsync(Token));
            await service.RequestReplenishmentAsync(VarietyA, 2, Token);
            time.Advance(TimeSpan.FromMinutes(10));
            await service.RequestReplenishmentAsync(VarietyA, 3, Token); // 待っているあいだに増えても、待ちはじめは変えない
        }

        var outstanding = Assert.Single((await (await OpenAsync()).LoadAsync(Token)).OutstandingReplenishments);
        Assert.Equal((VarietyA, 3, FixedNow), (outstanding.Variety, outstanding.Count, outstanding.WaitingSince));
    }

    [Fact]
    public async Task 再起動しても出庫が終わらないと知らせる期限を頼んだ時刻から数え取り消したら残さない()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        var time = new FakeTimeProvider(FixedNow);
        var (c1, c2) = (new ConsumableId("C-1"), new ConsumableId("C-2"));
        using (var service = ConsumablesFixture.Create(time: time, persistence: store, deviceRegistry: _devices, stationRegistry: _devices))
        {
            service.LoadConfiguration(await store.LoadAsync(Token));
            foreach (var id in new[] { c1, c2 })
            {
                service.RegisterConsumable(id, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
                await service.RequestShipmentAsync(id, new OperatorName("tester"), Token);
            }

            await service.CancelShipmentAsync(c2, new OperatorName("tester"), Token);
        }

        time.Advance(TimeSpan.FromMinutes(70)); // 止まっているあいだに、期限を過ぎた
        var events = new RecordingPublisher();
        var reopened = await OpenAsync();
        using var restarted = ConsumablesFixture.Create(time: time, publisher: events, persistence: reopened, deviceRegistry: _devices, stationRegistry: _devices);
        restarted.LoadConfiguration(await reopened.LoadAsync(Token));
        time.Advance(TimeSpan.Zero);
        await restarted.WhenTimersIdleAsync();

        var overdue = Assert.Single(events.Published.OfType<ShipmentOverdue>());
        Assert.Equal((c1, FixedNow), (overdue.Consumable, overdue.RequestedAt));
        Assert.Equal(c2, Assert.Single(restarted.GetStationStock(VarietyA)).Consumable);
    }

    [Fact]
    public async Task 再起動したときAGVの中にあった消耗品は所在不明にして返し所在不明として残す()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        var c1 = new ConsumableId("C-1");
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            service.RegisterConsumable(c1, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new OnAgv(new TransportId(5)));
        }

        var reopened = await OpenAsync();
        using (var restarted = ConsumablesFixture.Create(time: new FakeTimeProvider(FixedNow), persistence: reopened, deviceRegistry: _devices, stationRegistry: _devices))
        {
            Assert.Equal([c1], restarted.LoadConfiguration(await reopened.LoadAsync(Token)));
            Assert.Equal(new LostLocation(), restarted.GetConsumable(c1).Location);
        }

        var again = await OpenAsync();
        using var third = ConsumablesFixture.Create(time: new FakeTimeProvider(FixedNow), persistence: again, deviceRegistry: _devices, stationRegistry: _devices);
        Assert.Empty(third.LoadConfiguration(await again.LoadAsync(Token))); // 所在不明として残っている
        Assert.Equal(new LostLocation(), third.GetConsumable(c1).Location);
    }

    [Fact]
    public async Task ステーションの選び方を保存し次に開いたときに戻す()
    {
        var store = await OpenAsync();
        Assert.Equal(StationSelectionRule.Nearest, (await store.LoadAsync(Token)).StationSelection);

        store.SaveStationSelection(StationSelectionRule.Oldest);

        Assert.Equal(StationSelectionRule.Oldest, (await (await OpenAsync()).LoadAsync(Token)).StationSelection);
    }

    [Fact]
    public async Task 品種を消すと入庫の予定とストッカーの設定の行も一緒に消える()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            await service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 0, [VarietyB] = 1 }, Token);
            Assert.Equal(ConfigurationChangeResult.Saved, await service.AddExpectedArrivalAsync(new ConsumableId("C-1"), VarietyA, Token));
            Assert.Equal(ConfigurationChangeResult.Saved, await service.AddExpectedArrivalAsync(new ConsumableId("C-2"), VarietyB, Token));

            Assert.Equal(ConfigurationChangeResult.Saved, await service.DeleteVarietyAsync(VarietyA, Token));
            await service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int>(), Token);
            Assert.Equal(ConfigurationChangeResult.Saved, await service.DeleteVarietyAsync(VarietyB, Token));
        }

        var configuration = await (await OpenAsync()).LoadAsync(Token);

        Assert.Empty(configuration.Varieties);
        Assert.Empty(configuration.ExpectedArrivals);
        Assert.Empty(Assert.Single(configuration.StockerSettings).Counts);
    }

    [Fact]
    public async Task 品種を消してもほかの品種のストッカーの設定と入庫の予定は残る()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        using (var service = ServiceFrom(await store.LoadAsync(Token), store))
        {
            await service.SetStockerSettingAsync(Device, new Dictionary<VarietyId, int> { [VarietyA] = 0, [VarietyB] = 1 }, Token);
            await service.AddExpectedArrivalAsync(new ConsumableId("C-2"), VarietyB, Token);
            Assert.Equal(ConfigurationChangeResult.Saved, await service.DeleteVarietyAsync(VarietyA, Token));
        }

        var configuration = await (await OpenAsync()).LoadAsync(Token);

        Assert.Equal(new Dictionary<VarietyId, int> { [VarietyB] = 1 }, Assert.Single(configuration.StockerSettings).Counts);
        Assert.Equal([(new ConsumableId("C-2"), VarietyB)], configuration.ExpectedArrivals.Select(e => (e.Consumable, e.Variety)));
    }

    // ---- 装置の登録（Equipment）とのつながり ----

    [Fact]
    public async Task 装置の登録にあって消耗品の設定のない装置はストッカーも置き場所もない装置として読む()
    {
        // ワークだけの装置や、消耗品の設定を保存できなかった装置
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        await _devices.AddAsync(new DeviceRegistration(new DeviceSerialNumber("WK0001"), new PanelId("W"), new DeviceKind("WK")), new HashSet<PanelId> { new("W") }, Token);

        var loaded = (await (await OpenAsync()).LoadAsync(Token)).Devices;

        Assert.Equal(["D1", "WK0001"], loaded.Select(d => d.Id.Value));
        var workOnly = loaded[1];
        Assert.Equal(new PanelId("W"), workOnly.TransferPanel);
        Assert.Empty(workOnly.SlotsPerStocker);
        Assert.Equal(0, workOnly.PlatePlaces);
    }

    [Fact]
    public async Task 受け渡しパネルは装置の登録から読む()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        await _devices.UpdateAsync(new DeviceRegistration(Device, new PanelId("D9"), new DeviceKind("K")), new HashSet<PanelId> { new("D9") }, Token);

        var loaded = (await (await OpenAsync()).LoadAsync(Token)).Devices;

        Assert.Equal(new PanelId("D9"), Assert.Single(loaded).TransferPanel);
    }

    [Fact]
    public async Task 登録にあって消耗品の設定のないステーションは扱う種類なしとして読み設定があるのに登録になければ読めない()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        var bare = new StationSerialNumber("ST0009");
        await _devices.AddAsync(new StationRegistration(bare, new PanelId("S9")), new HashSet<PanelId> { new("S9") }, Token);

        var stations = (await (await OpenAsync()).LoadAsync(Token)).Stations;

        var loaded = Assert.Single(stations, s => s.Id == bare);
        Assert.Equal(new PanelId("S9"), loaded.TransferPanel);
        Assert.Empty(loaded.Kinds);

        await _devices.RemoveAsync(Station, Token);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await (await OpenAsync()).LoadAsync(Token));
        Assert.Contains(Station.Value, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 消耗品の設定があるのに装置の登録にない装置があれば読めない()
    {
        var store = await OpenAsync();
        await AddBasicsAsync(store);
        await _devices.RemoveAsync(Device, Token);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await (await OpenAsync()).LoadAsync(Token));

        Assert.Contains("D1", error.Message, StringComparison.Ordinal);
    }
}
