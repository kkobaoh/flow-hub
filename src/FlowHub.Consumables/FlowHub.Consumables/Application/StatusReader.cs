using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 画面に出す様子（装置とステーションの様子、消耗品の記録、消耗品の構成）と、消耗品のこれまでの動き。読むだけで、状態は変えない
/// （条件に合わなくなった指名を外すことだけは、読む前に行う）。
/// </summary>
internal sealed class StatusReader(ConsumablesState state, IDeviceRegistry? deviceRegistry)
{
    /// <summary>装置とステーションの、今の様子。</summary>
    public ConsumablesStatuses ReadStatuses() => state.Locked(() =>
    {
        state.ForgetInvalidDesignations();
        var devices = state.Catalog.Devices.Keys.OrderBy(d => d.Value, StringComparer.Ordinal).Select(DeviceStatusOf).ToArray();
        var stations = state.Catalog.Stations.Keys.OrderBy(s => s.Value, StringComparer.Ordinal).Select(StationStatusOf).ToArray();
        var varieties = state.Catalog.Varieties.Keys.OrderBy(v => v.Value, StringComparer.Ordinal).ToArray();
        return new ConsumablesStatuses(devices, stations, varieties);
    });

    /// <summary>すべての消耗品の記録（ID の順。消耗品の検索の画面に出す）。</summary>
    public IReadOnlyList<ConsumableRecord> ReadConsumables() => state.Locked(() =>
    {
        state.ForgetInvalidDesignations();
        return state.Ledger.Items
            .OrderBy(c => c.Id.Value, StringComparer.Ordinal)
            .Select(c => new ConsumableRecord(
                c.Id,
                ConsumablesState.VarietyOf(c),
                c.Kind is { } kind ? ConsumableProcessType.Of(state.KindSettings(kind).ProcessType) : ConsumableProcessType.Unknown,
                c.Condition,
                c.Location,
                c.Check,
                state.Ledger.TryGetDeliveryTarget(c.Id, out var device) ? new DeliveryReservation(device)
                    : state.Ledger.IsReservedForRecovery(c.Id) ? new RecoveryReservation()
                    : new NoReservation(),
                state.Ledger.TryGetDesignation(c.Id, out var designated) ? DeviceTarget.To(designated) : DeviceTarget.None,
                state.Ledger.IsShipping(c.Id)))
            .ToArray();
    });

    private DeviceStatus DeviceStatusOf(DeviceSerialNumber device)
    {
        var needs = state.Evaluate(device);
        var atDevice = state.Ledger.Items.Where(c => c.Location switch
        {
            InStocker s => s.Device == device,
            LostInSlot u => u.Device == device,
            _ => false,
        }).ToArray();

        // 回収待ち：回収が要るがまだ頼んでいないもの（判断の結果）と、回収を頼んでまだ取り出していないもの
        var collectWaiting = needs.Recoveries.Count + atDevice.Count(c => state.Ledger.IsReservedForRecovery(c.Id));

        var mismatched = atDevice
            .Select(c => c.Location)
            .OfType<LostInSlot>()
            .Select(u => u.Slot)
            .Distinct()
            .Order()
            .ToArray();

        // ある新品：ストッカーにある新品と、届ける途中のもの（届ける予約をしたものと、受け渡し部にある新品）
        var reserved = state.Ledger.ReservedFor(device).ToArray();
        var have = atDevice
            .Where(c => c.Location is InStocker && c.Condition == ConsumableCondition.New)
            .Concat(reserved)
            .Concat(state.Ledger.Items.Where(c => c.Location is AtTransferUnit u && u.Device == device && c.Condition == ConsumableCondition.New))
            .Where(c => c.Variety is not null)
            .GroupBy(c => c.Variety!)
            .ToDictionary(g => g.Key, g => g.Count());
        var deviceSetting = state.Catalog.Settings.GetValueOrDefault(device) ?? DeviceStockerSetting.Empty;
        var setting = deviceSetting.Counts;
        var stocker = setting.Keys.Union(have.Keys)
            .OrderBy(v => v.Value, StringComparer.Ordinal)
            .Select(v => new StockerLine(v, setting.GetValueOrDefault(v), have.GetValueOrDefault(v)) { Priority = deviceSetting.PriorityOf(v) })
            .ToArray();

        var setupErrors = state.SetupErrors.TryGetValue(device, out var errors) ? errors.OrderBy(v => v.Value, StringComparer.Ordinal).ToArray() : [];
        var needed = needs.Recoveries.ToDictionary(r => r.Consumable, r => r.Reason);
        HeldConsumable Held(ConsumableItem c) => new(
            c.Id,
            ConsumablesState.VarietyOf(c),
            c.Condition,
            Mismatched: c.Location is UnknownLocation,
            DiscardRequested: state.Ledger.IsDiscardRequested(c.Id),
            state.Ledger.IsReservedForRecovery(c.Id) ? new RecoveryRequested() : needed.TryGetValue(c.Id, out var reason) ? new RecoveryNeeded(reason) : new NotRecovering());
        HeldConsumable[] HeldWhere(Func<ConsumableLocation, bool> where) =>
            state.Ledger.Items.Where(c => where(c.Location)).OrderBy(c => c.Id.Value, StringComparer.Ordinal).Select(Held).ToArray();

        var slots = state.Layout(device).AllSlots
            .Select(slot => new StockerSlot(
                slot,
                atDevice.FirstOrDefault(c => SlotOfLocation(c.Location) == slot) is { } here ? new OccupiedSlot(Held(here)) : new EmptySlot()))
            .ToArray();

        return new DeviceStatus(
            device,
            needs.Shortages.Values.Sum(),
            collectWaiting,
            mismatched,
            setupErrors,
            stocker,
            new SlotSummary(state.Layout(device).SlotsPerStocker.Sum(), needs.FreeSlots, reserved.Length),
            Processing: HeldWhere(l => l is InProcessing p && p.Device == device),
            StockerSlots: slots,
            Handover: HeldWhere(l => l is AtTransferUnit u && u.Device == device),
            TransferPanel: state.Layout(device).TransferPanel)
        {
            PlatePlaces = [.. Enumerable.Range(1, state.Layout(device).PlatePlaces).Select(place => (deviceSetting.Places.TryGetValue(place, out var placeSetting)
                ? new PlatePlaceLine(place, [.. placeSetting.Counts.OrderBy(c => c.Key.Value, StringComparer.Ordinal).Select(c => new PlaceCount(c.Key, c.Value))]) { Priority = placeSetting.Priority }
                : new PlatePlaceLine(place, [])) with { Plate = PlacePlateOf(device, place, Held), NeedsCheck = state.PlatePlaces.NeedsCheck(device, place) })],
        };
    }

    /// <summary>ストッカーにあるもの、現物がスロットにある所在不明のもののスロット。</summary>
    private static SlotRef? SlotOfLocation(ConsumableLocation location) => location switch
    {
        InStocker s => s.Slot,
        LostInSlot u => u.Slot,
        _ => null,
    };

    private StationStatus StationStatusOf(StationSerialNumber station)
    {
        var here = state.Ledger.Items.Where(c => c.Location is AtStation s && s.Station == station).ToArray();
        var available = here
            .Where(state.Ledger.IsFreeStock)
            .GroupBy(c => c.Variety!)
            .ToDictionary(g => g.Key, g => g.Count());
        var reserved = here
            .Where(c => state.Ledger.IsReservedForDelivery(c.Id) && c.Variety is not null)
            .GroupBy(c => c.Variety!)
            .ToDictionary(g => g.Key, g => g.Count());
        var stock = state.Catalog.Varieties.Keys
            .OrderBy(v => v.Value, StringComparer.Ordinal)
            .Select(v => new StationLine(v, available.GetValueOrDefault(v), reserved.GetValueOrDefault(v), state.Replenishment.Outstanding(v)))
            .ToArray();
        var items = here
            .OrderBy(c => c.Id.Value, StringComparer.Ordinal)
            .Select(c => new StationItem(c.Id, ConsumablesState.VarietyOf(c), c.Condition, state.Ledger.ArrivedAt(c.Id), StationItemStateOf(c)))
            .ToArray();
        return new StationStatus(station, here.Count(c => c.NeedsCheck), state.Replenishment.TotalOutstanding, stock, items, state.Station(station).TransferPanel)
        {
            EmptyPlates = state.StationPlates.EmptyAt(station),
            PlateRequests = [.. state.PlateRequests.At(station)
                .Select(r => new StationPlateRequest(r.Id, r.Device, r.Place, r.Contents, r.Stage, r.RequestedAt, r.UnansweredNoticed))],
        };
    }

    /// <summary>置き場所のプレートの様子（置いてあれば載っているもの、頼んでいればその頼み）。</summary>
    private PlacePlate PlacePlateOf(DeviceSerialNumber device, int place, Func<ConsumableItem, HeldConsumable> held)
    {
        if (state.PlatePlaces.PlacedType(device, place) is { } plateType)
        {
            return new PlacedPlacePlate(
                plateType,
                [.. state.Ledger.Items
                    .Where(c => c.Location == new OnPlate(device, place))
                    .OrderBy(c => c.Id.Value, StringComparer.Ordinal)
                    .Select(held)])
            {
                Recovery = state.PlatePlaces.RecoveryStatusOf(device, place, state.HasTakenFrom(device, place)),
            };
        }

        return state.PlateRequests.For(device, place) is { } request
            ? new RequestedPlacePlate(request.Id, request.Station, request.Stage)
            : PlacePlate.None;
    }

    /// <summary>ステーションにある消耗品の状態（要確認、出庫を頼んだ、届ける予約、指名、の順に1つ）。</summary>
    private StationItemState StationItemStateOf(ConsumableItem consumable)
    {
        if (consumable.NeedsCheck)
        {
            return new CheckNeeded(consumable.Check);
        }

        if (state.Ledger.IsShipping(consumable.Id))
        {
            return new ShippingRequested();
        }

        if (state.Ledger.TryGetDeliveryTarget(consumable.Id, out var reservedFor))
        {
            return new ReservedForDelivery(reservedFor);
        }

        if (state.Ledger.TryGetDesignation(consumable.Id, out var designatedFor))
        {
            return new DesignatedFor(designatedFor);
        }

        return state.IsDeliverable(consumable) ? new Deliverable() : new NotDeliverable();
    }

    /// <summary>画面に出す、消耗品の構成。</summary>
    public ConsumablesConfigurationView ReadConfiguration() => state.Locked(() =>
    {
        var processTypes = state.Catalog.ProcessTypes.OrderBy(p => p.Value, StringComparer.Ordinal).ToArray();
        var kinds = ConsumableKind.All
            .Select(kind => new ConsumableKindView(
                kind,
                state.Catalog.Kinds.TryGetValue(kind, out var settings) ? KindSetup.Of(settings) : KindSetup.NotSetUp,
                state.HasVarieties(kind)))
            .ToArray();
        var plateTypes = state.Catalog.PlateTypes.Values
            .OrderBy(p => p.Id.Value, StringComparer.Ordinal)
            .Select(p => new PlateTypeView(p, state.PlateTypeUsers(p.Id))
            {
                EmptyPlates = state.StationPlates.EmptyOf(p.Id),
            })
            .ToArray();
        var varieties = state.Catalog.Varieties
            .OrderBy(pair => pair.Key.Value, StringComparer.Ordinal)
            .Select(pair => new VarietyConfigurationView(
                pair.Key,
                pair.Value.Kind,
                state.Replenishment.ExpectedOf(pair.Key),
                state.Ledger.Items.Where(c => c.Variety == pair.Key).Select(c => c.Id).OrderBy(id => id.Value, StringComparer.Ordinal).ToArray(),
                state.IsVarietyInUse(pair.Key)))
            .ToArray();
        return new ConsumablesConfigurationView(processTypes, varieties, DeviceConfigurations(), StationConfigurations())
        {
            Kinds = kinds,
            PlateTypes = plateTypes,
            StationSelection = state.StationSelection,
            PlateCarrier = state.PlateCarrier,
        };
    });

    /// <summary>画面に出す装置の構成（ロックの中で呼ぶ）。</summary>
    private DeviceConfigurationView[] DeviceConfigurations() =>
        state.Catalog.Devices.Values
            .OrderBy(d => d.Id.Value, StringComparer.Ordinal)
            .Select(d => new DeviceConfigurationView(d.Id, d.TransferPanel, d.SlotsPerStocker.ToArray(), state.OccupiedSlots(d.Id).Order().ToArray(), state.IsDeviceInUse(d.Id))
            {
                SlotRanks = d.SlotRanks,
                PlatePlaces = d.PlatePlaces,
                Registration = deviceRegistry?.Find(d.Id) ?? DeviceLookup.Unknown,
            })
            .ToArray();

    /// <summary>画面に出すステーションの構成（ロックの中で呼ぶ）。</summary>
    private StationConfigurationView[] StationConfigurations() =>
        state.Catalog.Stations.Values
            .OrderBy(s => s.Id.Value, StringComparer.Ordinal)
            .Select(s => new StationConfigurationView(s.Id, s.TransferPanel, state.IsStationInUse(s.Id)) { Kinds = s.Kinds })
            .ToArray();

    // ---- これまでの動き ----

    /// <summary>
    /// 消耗品のこれまでの動きを、新しい順に読む（docs/domain/consumables.md「消耗品のこれまでの動き」）。削除した消耗品の記録も、同じ ID で読める。
    /// </summary>
    /// <param name="skip">新しいほうから読み飛ばす件数（0以上）。</param>
    /// <param name="take">読む件数（1以上）。</param>
    public ConsumableHistoryPage ReadHistory(ConsumableId id, int skip, int take)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(take);
        return state.History.Read(id, skip, take);
    }

    /// <summary>残す期間より古い記録を消す。</summary>
    /// <param name="retention">残す期間（0より長い）。</param>
    public void PurgeHistory(TimeSpan retention)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(retention, TimeSpan.Zero);
        state.History.DeleteOlderThan(state.Time.GetUtcNow() - retention);
    }
}
