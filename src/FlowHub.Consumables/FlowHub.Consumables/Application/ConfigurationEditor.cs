using System.Diagnostics;
using System.Runtime.ExceptionServices;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 消耗品の構成の読み込み（起動したとき）と、動いている間に加える・変える・消すこと（加工の種類、消耗品の種類、プレートの種類、品種、入庫の予定、
/// ストッカーの設定、ステーションの選び方、プレートを運ぶキャリアの種類）。変えたら保存し、判断にかかわるので在庫が変わったことを知らせる。名前（ID）は変えられない。
/// </summary>
/// <remarks>構成を変える包み（<see cref="ChangeConfigurationAsync(string, Func{Task{ConfigurationOutcome}}, CancellationToken)"/>）は、<see cref="EquipmentEditor"/> も通る。</remarks>
internal sealed class ConfigurationEditor(ConsumablesState state, ConsumablesOutbound outbound, StationDesk stationDesk, PlateLogistics plates)
{
    /// <summary>
    /// 再起動したときに、AGV が積んでいたので頼みを終えたプレート（読み込む前の記録。積んだ搬送が残らないので、プレートも所在不明。
    /// 届け先の置き場所は「確かめてください」にした。docs/domain/system.md「外部とのやり取りと、再起動の決まり」。D9）。読み込む前は空。
    /// </summary>
    public IReadOnlyList<PlateRequestRecord> PlatesLostOnRestart { get; private set; } = [];

    /// <summary>
    /// 保存しておいた構成のデータを読み込む（起動したとき）。もう一度は保存しない。
    /// </summary>
    /// <returns>
    /// 再起動したときに、記録で AGV の中にあったので所在不明にした消耗品（積んだ搬送が残らないので、どこにあるか決まらない。基本の原則2）。
    /// </returns>
    public IReadOnlyList<ConsumableId> LoadConfiguration(ConsumablesConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return state.Locked(() =>
        {
            foreach (var processType in configuration.ProcessTypes)
            {
                state.Catalog.RegisterProcessType(processType);
            }

            foreach (var plateType in configuration.PlateTypes)
            {
                state.Catalog.RegisterPlateType(plateType);
            }

            foreach (var kind in configuration.Kinds)
            {
                state.Catalog.RegisterKind(kind);
            }

            foreach (var variety in configuration.Varieties)
            {
                state.Catalog.RegisterVariety(variety.Variety, variety.Kind);
            }

            foreach (var device in configuration.Devices)
            {
                state.Catalog.RegisterDevice(device);
            }

            foreach (var station in configuration.Stations)
            {
                state.Catalog.RegisterStation(station);
            }

            foreach (var setting in configuration.StockerSettings)
            {
                state.Layout(setting.Device);
                state.Catalog.PutSetting(setting.Device, new DeviceStockerSetting(setting.Counts, setting.Priorities, setting.Places));
            }

            state.StationSelection = configuration.StationSelection;
            state.PlateCarrier = configuration.PlateCarrier;
            var started = state.Time.GetUtcNow();
            foreach (var since in configuration.PlateNeededSince)
            {
                state.Layout(since.Device);
                state.PlatePlaces.NoteSettingChanged(since.Device, since.Place, since.Since);
            }

            foreach (var (device, setting) in state.Catalog.Settings)
            {
                foreach (var place in setting.Places.Keys.Where(p => !configuration.PlateNeededSince.Any(n => n.Device == device && n.Place == p)))
                {
                    // 残していなければ（この仕組みより前の DB）、空いた時刻はわからない。並べる順のために起動した時刻を使うが、
                    // 推測なので DB には残さない（事実として残さない。基本の原則2）
                    state.PlatePlaces.NoteSettingChanged(device, place, started);
                }
            }

            stationDesk.LoadPlateRequests(configuration.PlateRequests);
            foreach (var placed in configuration.PlacedPlates)
            {
                state.Layout(placed.Device);
                state.PlatePlaces.Place(placed.Device, placed.Place, placed.PlateType);
            }

            foreach (var recovery in configuration.PlateRecoveries)
            {
                state.PlatePlaces.RestoreRecovery(recovery.Device, recovery.Place, recovery.DecidedAt, recovery.Reason);
            }

            foreach (var toCheck in configuration.PlatePlacesToCheck)
            {
                state.Layout(toCheck.Device);
                state.PlatePlaces.MarkNeedsCheck(toCheck.Device, toCheck.Place);
            }

            foreach (var refused in configuration.RefusedStations)
            {
                state.Station(refused);
                state.StationPlates.NoteRefused(refused);
            }

            foreach (var error in configuration.SetupErrors)
            {
                state.Layout(error.Device);
                state.RestoreSetupError(error.Device, error.Variety);
            }
            foreach (var empty in configuration.EmptyPlates)
            {
                state.Station(empty.Station);
                state.StationPlates.Restore(empty.Station, empty.PlateType, empty.Count);
            }

            foreach (var number in configuration.EmptyPlatesReportNumbers)
            {
                state.Station(number.Station);
                state.StationPlates.RestoreReportNumber(number.Station, number.Last);
            }

            foreach (var arrival in configuration.ExpectedArrivals)
            {
                state.VarietyKind(arrival.Variety);
                state.Replenishment.Expect(arrival.Consumable, arrival.Variety);
            }

            // 消耗品と補充待ち。届ける・回収する予約は残していない（搬送が残らないので、スタートしたら判断し直す）
            foreach (var record in configuration.Consumables)
            {
                state.Ledger.Restore(record);
                if (record.ArrivedUnregistered)
                {
                    state.Replenishment.RestoreArrivedUnregistered(record.Id);
                }
            }

            foreach (var outstanding in configuration.OutstandingReplenishments)
            {
                state.Replenishment.RestoreOutstanding(outstanding.Variety, outstanding.Count);
            }

            // 補充と出庫の待ちは、DB に残した、頼んだ時刻から数え続ける（docs/domain/system.md「期限の共通の決まり」）
            state.ReplenishmentWatch.Restored(configuration.OutstandingReplenishments);
            state.ShipmentWatch.Follow(state.Ledger.Shipping);

            // 届ける搬送を頼んでいたプレート：搬送は残らないので、まだ積んでいなければ「搬送を頼んでいない」に戻して頼み直す。
            // 積んでいたら（載っているものが AGV の中）、プレートも所在不明として頼みを終える（DB にも残す。docs/domain/system.md「外部とのやり取りと、再起動の決まり」。D9）。
            // 届け先の置き場所は「確かめてください」にして、人が解くまで頼まない（DB にも残す。2026-12-11 に決定）
            var lostPlates = new List<PlateRequestRecord>();
            foreach (var request in state.PlateRequests.WithDelivery())
            {
                if (request.Delivery is PlateDeliveryRequested { Transport: var transport } && state.Ledger.Carried(transport).Count > 0)
                {
                    lostPlates.Add(request);
                    stationDesk.Apply(state.PlateRequests.Close(request.Id));
                    plates.MarkPlaceToCheck(request.Device, request.Place);
                }
                else
                {
                    stationDesk.Apply(state.PlateRequests.SetDelivery(request.Id, PlateDelivery.NotRequested));
                }
            }

            PlatesLostOnRestart = lostPlates;

            // AGV の中にあったものは、積んだ搬送が残らないので、どこにあるか決まらない。所在不明にして、人の確認を待つ（DB にも残す）
            ConsumableId[] lost = [.. configuration.Consumables.Where(r => r.Location is OnAgv).Select(r => r.Id)];
            foreach (var id in lost)
            {
                state.MarkLost(id);
            }

            return (IReadOnlyList<ConsumableId>)lost;
        });
    }

    /// <summary>
    /// 品種と、その品種が属する消耗品の種類を登録する。消耗品の種類は、先に決めておく。
    /// </summary>
    public void RegisterVariety(VarietyId variety, ConsumableKind kind) => state.Locked(() => state.Catalog.RegisterVariety(variety, kind));

    public void RegisterDevice(DeviceLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        state.Locked(() => state.Catalog.RegisterDevice(layout));
    }

    public void RegisterStation(StationLayout layout)
    {
        ArgumentNullException.ThrowIfNull(layout);
        state.Locked(() => state.Catalog.RegisterStation(layout));
    }

    public void RegisterProcessType(ProcessTypeId processType)
    {
        ArgumentNullException.ThrowIfNull(processType);
        state.Locked(() => state.Catalog.RegisterProcessType(processType));
    }

    public void RegisterPlateType(PlateTypeSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        state.Locked(() => state.Catalog.RegisterPlateType(settings));
    }

    /// <summary>消耗品の種類の設定を登録する。加工の種類とプレートの種類は、先に登録しておく。</summary>
    public void RegisterKind(ConsumableKindSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        state.Locked(() => state.Catalog.RegisterKind(settings));
    }

    /// <summary>
    /// 消耗品を登録する（ステーションへの入庫や、画面からの手入力）。
    /// </summary>
    public void RegisterConsumable(
        ConsumableId id, VarietyId variety, ConsumableKind kind, ConsumableCondition condition, ConsumableLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        state.Locked(() =>
        {
            if (state.Ledger.Contains(id))
            {
                throw new InvalidOperationException($"消耗品 {id} はすでに登録されています。");
            }

            state.Put(new ConsumableItem(id, variety, kind, condition, location));
            state.NoteArrival(id, location);
        });
    }

    // ---- ストッカーの設定 ----

    /// <summary>
    /// 装置のストッカーの設定（品種ごとにストックしておく個数）を変える。装置ごとの優先度は、どの品種にも設定しない。
    /// </summary>
    /// <returns>保存したか。個数の合計がスロットの数を超えていたら、保存しない。</returns>
    public Task<StockerSettingResult> SetStockerSettingAsync(DeviceSerialNumber device, IReadOnlyDictionary<VarietyId, int> counts, CancellationToken cancellationToken) =>
        SetStockerSettingAsync(device, counts, new Dictionary<VarietyId, DevicePriority>(), cancellationToken);

    /// <summary>
    /// 装置のスロットのストッカーの設定（品種ごとにストックしておく個数と、装置ごとの優先度）を変える。プレートの置き場所の設定は、そのままにする。
    /// </summary>
    /// <param name="priorities">品種ごとの装置ごとの優先度（設定したものだけ。設定にない品種には付けられない）。</param>
    /// <returns>保存したか。個数の合計がスロットの数を超えているなどで、保存しないこともある。</returns>
    /// <exception cref="ArgumentException">設定にない品種に優先度を付けたとき。</exception>
    public Task<StockerSettingResult> SetStockerSettingAsync(
        DeviceSerialNumber device,
        IReadOnlyDictionary<VarietyId, int> counts,
        IReadOnlyDictionary<VarietyId, DevicePriority> priorities,
        CancellationToken cancellationToken) =>
        SetStockerSettingCoreAsync(device, counts, priorities, places: null, cancellationToken);

    /// <summary>
    /// 装置のストッカーの設定を、スロットの設定とプレートの置き場所ごとの設定のまとめて変える（docs/domain/consumables.md「装置のストッカー」）。
    /// </summary>
    /// <param name="places">プレートの置き場所ごとの設定（設定する置き場所だけ。ない置き場所は設定なしになる）。</param>
    /// <exception cref="ArgumentException">設定にない品種に優先度を付けたとき。</exception>
    public Task<StockerSettingResult> SetStockerSettingAsync(
        DeviceSerialNumber device,
        IReadOnlyDictionary<VarietyId, int> counts,
        IReadOnlyDictionary<VarietyId, DevicePriority> priorities,
        IReadOnlyDictionary<int, PlatePlaceSetting> places,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(places);
        return SetStockerSettingCoreAsync(device, counts, priorities, places, cancellationToken);
    }

    /// <param name="places">置き場所ごとの設定。null なら、今の置き場所の設定のまま。</param>
    private async Task<StockerSettingResult> SetStockerSettingCoreAsync(
        DeviceSerialNumber device,
        IReadOnlyDictionary<VarietyId, int> counts,
        IReadOnlyDictionary<VarietyId, DevicePriority> priorities,
        IReadOnlyDictionary<int, PlatePlaceSetting>? places,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(counts);
        ArgumentNullException.ThrowIfNull(priorities);

        var result = await state.LockedAsync(() =>
        {
            var layout = state.Layout(device);
            var current = state.Catalog.Settings.GetValueOrDefault(device) ?? DeviceStockerSetting.Empty;
            var setting = new DeviceStockerSetting(counts, priorities, places ?? current.Places);
            if (state.Catalog.Refusal(layout, setting) is { } refusal)
            {
                return refusal;
            }

            plates.ApplyPlaceSettingChanges(device, current, setting);
            state.Save(p => p.SaveStockerSetting(device, setting.Counts, setting.Priorities, setting.Places));
            state.Catalog.PutSetting(device, setting);
            state.ClearSetupErrors(device); // 設定を変えたら、段取り替えのエラーは片付いたものとする
            return StockerSettingResult.Saved;
        }, cancellationToken).ConfigureAwait(false);

        if (result == StockerSettingResult.Saved)
        {
            await outbound.PublishStockChangedAsync(CorrelationIds.Of("device", device), cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>
    /// 入庫する予定の消耗品の ID と品種の対応を、前もって登録する（上位システムか人が行う）。
    /// </summary>
    public void RegisterExpectedArrival(ConsumableId id, VarietyId variety) =>
        state.Locked(() =>
        {
            state.VarietyKind(variety);
            if (state.Ledger.Contains(id))
            {
                throw new InvalidOperationException($"消耗品 {id} はすでに登録されています。");
            }

            state.Replenishment.Expect(id, variety);
            state.Save(p => p.AddExpectedArrival(id, variety));
        });

    /// <summary>プレートを運ぶキャリアの種類を決める（次の判断から効く）。</summary>
    public Task<ConfigurationChangeResult> SetPlateCarrierAsync(CarrierTypeId carrier, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(carrier);
        return ChangeConfigurationAsync("plate-carrier", () =>
        {
            state.Save(p => p.SavePlateCarrier(carrier));
            state.PlateCarrier = PlateCarrier.Of(carrier);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>ステーションの選び方を変える（次の判断から効く）。</summary>
    public Task<ConfigurationChangeResult> SetStationSelectionAsync(StationSelectionRule rule, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync("station-selection", () =>
        {
            if (!Enum.IsDefined(rule))
            {
                throw new ArgumentOutOfRangeException(nameof(rule), rule, "知らない選び方です。");
            }

            state.Save(p => p.SaveStationSelection(rule));
            state.StationSelection = rule;
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>加工の種類を加える。</summary>
    public Task<ConfigurationChangeResult> AddProcessTypeAsync(ProcessTypeId processType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(processType);
        return ChangeConfigurationAsync(CorrelationIds.Of("process", processType), () =>
        {
            if (state.Catalog.ProcessTypes.Contains(processType))
            {
                return ConfigurationChangeResult.AlreadyRegistered;
            }

            state.Save(p => p.SaveProcessType(processType));
            state.Catalog.PutProcessType(processType);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>加工の種類を消す（その加工の種類に入れた消耗品の種類がないときだけ）。</summary>
    public Task<ConfigurationChangeResult> DeleteProcessTypeAsync(ProcessTypeId processType, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync(CorrelationIds.Of("process", processType), () =>
        {
            if (!state.Catalog.ProcessTypes.Contains(processType))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (state.Catalog.Kinds.Values.Any(k => k.ProcessType == processType))
            {
                return ConfigurationChangeResult.InUse;
            }

            state.Save(p => p.DeleteProcessType(processType));
            state.Catalog.RemoveProcessType(processType);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>
    /// 消耗品の種類の設定を決める（まだなら決め、決めてあれば変える）。加工の種類は、その消耗品の種類の品種があるあいだは変えられない。
    /// 運ぶものの設定（プレートの種類、キャリアの種類と個数）は、品種があっても変えられ、次の判断から効く。
    /// </summary>
    public Task<ConfigurationChangeResult> UpdateKindAsync(ConsumableKindSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ChangeConfigurationAsync(CorrelationIds.Of("kind", settings.Kind), () =>
        {
            if (state.Catalog.CannotUse(settings) is not null)
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (state.Catalog.Kinds.TryGetValue(settings.Kind, out var current)
                && current.ProcessType != settings.ProcessType
                && state.HasVarieties(settings.Kind))
            {
                return ConfigurationChangeResult.InUse;
            }

            if (state.Catalog.PlacesWouldExceed(kind => kind == settings.Kind ? settings : state.KindSettings(kind), plate => state.Catalog.PlateTypes[plate].Capacity))
            {
                return ConfigurationChangeResult.ExceedsStockerSetting;
            }

            state.Save(p => p.SaveKind(settings));
            state.Catalog.PutKind(settings);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>プレートの種類を加える。</summary>
    public Task<ConfigurationChangeResult> AddPlateTypeAsync(PlateTypeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ChangeConfigurationAsync(CorrelationIds.Of("plate", settings.Id), () =>
        {
            if (state.Catalog.PlateTypes.ContainsKey(settings.Id))
            {
                return ConfigurationChangeResult.AlreadyRegistered;
            }

            state.Save(p => p.SavePlateType(settings));
            state.Catalog.PutPlateType(settings);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>プレートの種類の1枚に載る個数を変える（使われていても変えられ、次の判断から効く）。</summary>
    public Task<ConfigurationChangeResult> UpdatePlateTypeAsync(PlateTypeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ChangeConfigurationAsync(CorrelationIds.Of("plate", settings.Id), () =>
        {
            if (!state.Catalog.PlateTypes.ContainsKey(settings.Id))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (state.Catalog.PlacesWouldExceed(state.KindSettings, plate => plate == settings.Id ? settings.Capacity : state.Catalog.PlateTypes[plate].Capacity))
            {
                return ConfigurationChangeResult.ExceedsStockerSetting;
            }

            state.Save(p => p.SavePlateType(settings));
            state.Catalog.PutPlateType(settings);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>プレートの種類を消す（使っている消耗品の種類がないときだけ）。</summary>
    public Task<ConfigurationChangeResult> DeletePlateTypeAsync(PlateTypeId plateType, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync(CorrelationIds.Of("plate", plateType), () =>
        {
            if (!state.Catalog.PlateTypes.ContainsKey(plateType))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (state.PlateTypeUsers(plateType).Length > 0)
            {
                return ConfigurationChangeResult.InUse;
            }

            state.Save(p => p.DeletePlateType(plateType));
            state.Catalog.RemovePlateType(plateType);
            state.StationPlates.ForgetPlateType(plateType);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>品種を加える（消耗品の種類を決めてあるときだけ）。</summary>
    public Task<ConfigurationChangeResult> AddVarietyAsync(VarietyId variety, ConsumableKind kind, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync(CorrelationIds.Of("variety", variety), () =>
        {
            if (state.Catalog.Varieties.ContainsKey(variety))
            {
                return ConfigurationChangeResult.AlreadyRegistered;
            }

            if (!state.Catalog.Kinds.ContainsKey(kind))
            {
                return ConfigurationChangeResult.NotFound;
            }

            state.Save(p => p.SaveVariety(variety, kind));
            state.Catalog.PutVariety(variety, kind);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>品種の消耗品の種類を変える（使われていないときだけ）。</summary>
    public Task<ConfigurationChangeResult> UpdateVarietyAsync(VarietyId variety, ConsumableKind kind, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync(CorrelationIds.Of("variety", variety), () =>
        {
            if (!state.Catalog.Varieties.TryGetValue(variety, out var current) || !state.Catalog.Kinds.ContainsKey(kind))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (current.Kind != kind && state.IsVarietyInUse(variety))
            {
                return ConfigurationChangeResult.InUse;
            }

            if (current.Kind != kind)
            {
                // 0 個の行だけ残っている設定から、その品種を外す（運び方や置き場所の消耗品の種類が合わなくなるため）
                foreach (var (device, setting) in state.Catalog.Settings.Where(s => s.Value.Mentions(variety)).ToArray())
                {
                    var next = setting.Without(variety);
                    state.Save(p => p.SaveStockerSetting(device, next.Counts, next.Priorities, next.Places));
                    state.Catalog.PutSetting(device, next);
                }
            }

            state.Save(p => p.SaveVariety(variety, kind));
            state.Catalog.PutVariety(variety, kind);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>
    /// 品種を消す（使われていないときだけ）。入庫の予定、ストッカーの設定に残っている個数 0 の行、補充を頼んだ数も一緒に消す。
    /// </summary>
    public Task<ConfigurationChangeResult> DeleteVarietyAsync(VarietyId variety, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync(CorrelationIds.Of("variety", variety), () =>
        {
            if (!state.Catalog.Varieties.ContainsKey(variety))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (state.IsVarietyInUse(variety))
            {
                return ConfigurationChangeResult.InUse;
            }

            state.Save(p => p.DeleteVariety(variety));
            state.Catalog.RemoveVariety(variety);
            foreach (var (device, setting) in state.Catalog.Settings.Where(s => s.Value.Mentions(variety)).ToArray())
            {
                state.Catalog.PutSetting(device, setting.Without(variety));
            }

            state.Replenishment.ForgetVariety(variety);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>入庫の予定（ID と品種の対応）を加える。どの品種にもまだ対応させておらず、消耗品の記録にもない ID だけ。</summary>
    public Task<ConfigurationChangeResult> AddExpectedArrivalAsync(ConsumableId id, VarietyId variety, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync(CorrelationIds.Of("arrival", id), () =>
        {
            if (state.Replenishment.IsExpected(id) || state.Ledger.Contains(id))
            {
                return ConfigurationChangeResult.AlreadyRegistered;
            }

            if (!state.Catalog.Varieties.ContainsKey(variety))
            {
                return ConfigurationChangeResult.NotFound;
            }

            state.Save(p => p.AddExpectedArrival(id, variety));
            state.Replenishment.Expect(id, variety);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>入庫の予定を外す（入庫の予定にある ID だけ。入庫した ID は、もう予定にない）。</summary>
    public Task<ConfigurationChangeResult> RemoveExpectedArrivalAsync(ConsumableId id, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync(CorrelationIds.Of("arrival", id), () =>
        {
            if (!state.Replenishment.IsExpected(id))
            {
                return ConfigurationChangeResult.NotFound;
            }

            state.Save(p => p.RemoveExpectedArrival(id));
            state.Replenishment.CancelExpectation(id);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>ロックの中で構成を変え、保存したら在庫が変わったことを知らせる（保存はロックの中で、知らせるのはロックの外で）。</summary>
    private Task<ConfigurationChangeResult> ChangeConfigurationAsync(
        string correlationId, Func<ConfigurationChangeResult> change, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync(correlationId, () => Task.FromResult<ConfigurationOutcome>(change()), cancellationToken);

    /// <summary>
    /// ロックの中で構成を変える。変える途中で、下のコンテキスト（装置の登録）へ書くのを待てる。
    /// ロックを取る順番は、消耗品の管理 → 下のコンテキスト（逆の向きには呼ばれない）。
    /// 装置の登録と消耗品の設定がずれたまま残ったら、ロックの外で知らせてから、失敗を呼んだ側へ伝える（基本の原則5）。
    /// </summary>
    public async Task<ConfigurationChangeResult> ChangeConfigurationAsync(
        string correlationId, Func<Task<ConfigurationOutcome>> change, CancellationToken cancellationToken)
    {
        var outcome = await state.LockedAsync(change, cancellationToken).ConfigureAwait(false);

        switch (outcome)
        {
            case ConfigurationFinished { Result: var result }:
                if (result == ConfigurationChangeResult.Saved)
                {
                    await outbound.PublishStockChangedAsync(CorrelationIds.Of("configuration", correlationId), cancellationToken).ConfigureAwait(false);
                }

                return result;
            case RegistrationDiverged diverged:
                await PublishDivergedAsync(diverged, EventMetadata.CreateRoot(correlationId, state.Time)).ConfigureAwait(false);
                if (diverged.ConsumablesChanged)
                {
                    await outbound.PublishStockChangedAsync(CorrelationIds.Of("configuration", correlationId), CancellationToken.None).ConfigureAwait(false);
                }

                ExceptionDispatchInfo.Throw(diverged.Failure);
                throw new UnreachableException();
            default:
                throw new InvalidOperationException($"想定していない構成の変更の結果です：{outcome}");
        }
    }

    /// <summary>登録と設定のずれを知らせる。</summary>
    private Task PublishDivergedAsync(RegistrationDiverged diverged, EventMetadata metadata) =>
        diverged switch
        {
            DeviceRegistrationLeft device => outbound.PublishAsync(new DeviceRegistrationDiverged(metadata, device.Device, device.Divergence), CancellationToken.None),
            StationRegistrationLeft station => outbound.PublishAsync(new StationRegistrationDiverged(metadata, station.Station, station.Divergence), CancellationToken.None),
            _ => throw new InvalidOperationException($"想定していない登録のずれです：{diverged}"),
        };
}
