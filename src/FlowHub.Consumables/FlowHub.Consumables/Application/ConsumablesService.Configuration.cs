using FlowHub.Dispatching.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 消耗品の構成（加工の種類、消耗品の種類、プレートの種類、品種、入庫の予定）を、動いている間に加える・変える・消す（消耗品の構成の画面から）。
/// 変えたら保存し、判断にかかわるので在庫が変わったことを知らせる。名前（ID）は変えられない。
/// </summary>
public sealed partial class ConsumablesService
{
    /// <summary>画面に出す、消耗品の構成。</summary>
    public ConsumablesConfigurationView ReadConfiguration() => Locked(() =>
    {
        var processTypes = _processTypes.OrderBy(p => p.Value, StringComparer.Ordinal).ToArray();
        var kinds = ConsumableKind.All
            .Select(kind => new ConsumableKindView(
                kind,
                _kinds.TryGetValue(kind, out var settings) ? KindSetup.Of(settings) : KindSetup.NotSetUp,
                HasVarieties(kind)))
            .ToArray();
        var plateTypes = _plateTypes.Values
            .OrderBy(p => p.Id.Value, StringComparer.Ordinal)
            .Select(p => new PlateTypeView(p, PlateTypeUsers(p.Id))
            {
                EmptyPlates = [.. _emptyPlates
                    .Where(e => e.Key.PlateType == p.Id)
                    .OrderBy(e => e.Key.Station.Value, StringComparer.Ordinal)
                    .Select(e => new EmptyPlateCount(e.Key.Station, e.Value))],
            })
            .ToArray();
        var varieties = _varieties
            .OrderBy(pair => pair.Key.Value, StringComparer.Ordinal)
            .Select(pair => new VarietyConfigurationView(
                pair.Key,
                pair.Value.Kind,
                _expected.Where(e => e.Value == pair.Key).Select(e => e.Key).OrderBy(id => id.Value, StringComparer.Ordinal).ToArray(),
                _consumables.Values.Where(c => c.Variety == pair.Key).Select(c => c.Id).OrderBy(id => id.Value, StringComparer.Ordinal).ToArray(),
                IsVarietyInUse(pair.Key)))
            .ToArray();
        return new ConsumablesConfigurationView(processTypes, varieties, DeviceConfigurations(), StationConfigurations())
        {
            Kinds = kinds,
            PlateTypes = plateTypes,
            StationSelection = _stationSelection,
            PlateCarrier = _plateCarrier,
        };
    });

    /// <summary>プレートを運ぶキャリアの種類を決める（次の判断から効く）。</summary>
    public Task<ConfigurationChangeResult> SetPlateCarrierAsync(CarrierTypeId carrier, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(carrier);
        return ChangeConfigurationAsync("plate-carrier", () =>
        {
            _persistence.SavePlateCarrier(carrier);
            _plateCarrier = PlateCarrier.Of(carrier);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>ステーションの、そのプレートの種類の空のプレートの枚数（知らせがなければ 0）。</summary>
    public int EmptyPlates(StationId station, PlateTypeId plateType) => Locked(() => _emptyPlates.GetValueOrDefault((station, plateType)));

    /// <summary>
    /// ステーションが、空のプレートの枚数を知らせてきた（人が足したり抜いたりしたときも）。知らせを正とする。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">枚数が負のとき。</exception>
    /// <exception cref="InvalidOperationException">ステーションかプレートの種類が登録されていないとき。</exception>
    public async Task ReportEmptyPlatesAsync(StationId station, PlateTypeId plateType, int count, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plateType);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        await LockedAsync(() =>
        {
            Station(station);
            if (!_plateTypes.ContainsKey(plateType))
            {
                throw new InvalidOperationException($"プレートの種類 {plateType} は登録されていません。");
            }

            _persistence.SaveEmptyPlates(station, plateType, count);
            if (count > _emptyPlates.GetValueOrDefault((station, plateType)))
            {
                _plateRefused.Remove(station); // 空のプレートが増えたので、また頼める
                _emptyShortNoticed.Remove((station, plateType));
            }

            _emptyPlates[(station, plateType)] = count;
            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);

        await PublishStockChangedAsync($"station:{station}", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>ステーションの選び方を変える（次の判断から効く）。</summary>
    public Task<ConfigurationChangeResult> SetStationSelectionAsync(StationSelectionRule rule, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync("station-selection", () =>
        {
            if (!Enum.IsDefined(rule))
            {
                throw new ArgumentOutOfRangeException(nameof(rule), rule, "知らない選び方です。");
            }

            _persistence.SaveStationSelection(rule);
            _stationSelection = rule;
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>加工の種類を加える。</summary>
    public Task<ConfigurationChangeResult> AddProcessTypeAsync(ProcessTypeId processType, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(processType);
        return ChangeConfigurationAsync($"process:{processType}", () =>
        {
            if (_processTypes.Contains(processType))
            {
                return ConfigurationChangeResult.AlreadyRegistered;
            }

            _persistence.SaveProcessType(processType);
            _processTypes.Add(processType);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>加工の種類を消す（その加工の種類に入れた消耗品の種類がないときだけ）。</summary>
    public Task<ConfigurationChangeResult> DeleteProcessTypeAsync(ProcessTypeId processType, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync($"process:{processType}", () =>
        {
            if (!_processTypes.Contains(processType))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (_kinds.Values.Any(k => k.ProcessType == processType))
            {
                return ConfigurationChangeResult.InUse;
            }

            _persistence.DeleteProcessType(processType);
            _processTypes.Remove(processType);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>
    /// 消耗品の種類の設定を決める（まだなら決め、決めてあれば変える）。加工の種類は、その消耗品の種類の品種があるあいだは変えられない。
    /// 運ぶものの設定（プレートの種類、キャリアの種類と個数）は、品種があっても変えられ、次の判断から効く。
    /// </summary>
    public Task<ConfigurationChangeResult> UpdateKindAsync(ConsumableKindSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ChangeConfigurationAsync($"kind:{settings.Kind}", () =>
        {
            if (CannotUse(settings) is not null)
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (_kinds.TryGetValue(settings.Kind, out var current)
                && current.ProcessType != settings.ProcessType
                && HasVarieties(settings.Kind))
            {
                return ConfigurationChangeResult.InUse;
            }

            if (PlacesWouldExceed(kind => kind == settings.Kind ? settings : KindSettings(kind), plate => _plateTypes[plate].Capacity))
            {
                return ConfigurationChangeResult.ExceedsStockerSetting;
            }

            _persistence.SaveKind(settings);
            _kinds[settings.Kind] = settings;
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>プレートの種類を加える。</summary>
    public Task<ConfigurationChangeResult> AddPlateTypeAsync(PlateTypeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ChangeConfigurationAsync($"plate:{settings.Id}", () =>
        {
            if (_plateTypes.ContainsKey(settings.Id))
            {
                return ConfigurationChangeResult.AlreadyRegistered;
            }

            _persistence.SavePlateType(settings);
            _plateTypes[settings.Id] = settings;
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>プレートの種類の1枚に載る個数を変える（使われていても変えられ、次の判断から効く）。</summary>
    public Task<ConfigurationChangeResult> UpdatePlateTypeAsync(PlateTypeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return ChangeConfigurationAsync($"plate:{settings.Id}", () =>
        {
            if (!_plateTypes.ContainsKey(settings.Id))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (PlacesWouldExceed(KindSettings, plate => plate == settings.Id ? settings.Capacity : _plateTypes[plate].Capacity))
            {
                return ConfigurationChangeResult.ExceedsStockerSetting;
            }

            _persistence.SavePlateType(settings);
            _plateTypes[settings.Id] = settings;
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>プレートの種類を消す（使っている消耗品の種類がないときだけ）。</summary>
    public Task<ConfigurationChangeResult> DeletePlateTypeAsync(PlateTypeId plateType, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync($"plate:{plateType}", () =>
        {
            if (!_plateTypes.ContainsKey(plateType))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (PlateTypeUsers(plateType).Length > 0)
            {
                return ConfigurationChangeResult.InUse;
            }

            _persistence.DeletePlateType(plateType);
            _plateTypes.Remove(plateType);
            foreach (var key in _emptyPlates.Keys.Where(k => k.PlateType == plateType).ToArray())
            {
                _emptyPlates.Remove(key);
            }
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>品種を加える（消耗品の種類を決めてあるときだけ）。</summary>
    public Task<ConfigurationChangeResult> AddVarietyAsync(VarietyId variety, ConsumableKind kind, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync($"variety:{variety}", () =>
        {
            if (_varieties.ContainsKey(variety))
            {
                return ConfigurationChangeResult.AlreadyRegistered;
            }

            if (!_kinds.ContainsKey(kind))
            {
                return ConfigurationChangeResult.NotFound;
            }

            _persistence.SaveVariety(variety, kind);
            _varieties[variety] = new VarietySetting(kind);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>品種の消耗品の種類を変える（使われていないときだけ）。</summary>
    public Task<ConfigurationChangeResult> UpdateVarietyAsync(VarietyId variety, ConsumableKind kind, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync($"variety:{variety}", () =>
        {
            if (!_varieties.TryGetValue(variety, out var current) || !_kinds.ContainsKey(kind))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (current.Kind != kind && IsVarietyInUse(variety))
            {
                return ConfigurationChangeResult.InUse;
            }

            if (current.Kind != kind)
            {
                // 0 個の行だけ残っている設定から、その品種を外す（運び方や置き場所の消耗品の種類が合わなくなるため）
                foreach (var (device, setting) in _settings.Where(s => s.Value.Mentions(variety)).ToArray())
                {
                    var next = setting.Without(variety);
                    _persistence.SaveStockerSetting(device, next.Counts, next.Priorities, next.Places);
                    _settings[device] = next;
                }
            }

            _persistence.SaveVariety(variety, kind);
            _varieties[variety] = new VarietySetting(kind);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>
    /// 品種を消す（使われていないときだけ）。入庫の予定、ストッカーの設定に残っている個数 0 の行、補充を頼んだ数も一緒に消す。
    /// </summary>
    public Task<ConfigurationChangeResult> DeleteVarietyAsync(VarietyId variety, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync($"variety:{variety}", () =>
        {
            if (!_varieties.ContainsKey(variety))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (IsVarietyInUse(variety))
            {
                return ConfigurationChangeResult.InUse;
            }

            _persistence.DeleteVariety(variety);
            _varieties.Remove(variety);
            foreach (var id in _expected.Where(e => e.Value == variety).Select(e => e.Key).ToArray())
            {
                _expected.Remove(id);
            }

            foreach (var (device, setting) in _settings.Where(s => s.Value.Mentions(variety)).ToArray())
            {
                _settings[device] = setting.Without(variety);
            }

            _outstanding.Remove(variety);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>入庫の予定（ID と品種の対応）を加える。どの品種にもまだ対応させておらず、消耗品の記録にもない ID だけ。</summary>
    public Task<ConfigurationChangeResult> AddExpectedArrivalAsync(ConsumableId id, VarietyId variety, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync($"arrival:{id}", () =>
        {
            if (_expected.ContainsKey(id) || _consumables.ContainsKey(id))
            {
                return ConfigurationChangeResult.AlreadyRegistered;
            }

            if (!_varieties.ContainsKey(variety))
            {
                return ConfigurationChangeResult.NotFound;
            }

            _persistence.AddExpectedArrival(id, variety);
            _expected[id] = variety;
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>入庫の予定を外す（入庫の予定にある ID だけ。入庫した ID は、もう予定にない）。</summary>
    public Task<ConfigurationChangeResult> RemoveExpectedArrivalAsync(ConsumableId id, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync($"arrival:{id}", () =>
        {
            if (!_expected.ContainsKey(id))
            {
                return ConfigurationChangeResult.NotFound;
            }

            _persistence.RemoveExpectedArrival(id);
            _expected.Remove(id);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>その消耗品の種類の品種があるか。</summary>
    private bool HasVarieties(ConsumableKind kind) => _varieties.Values.Any(v => v.Kind == kind);

    /// <summary>そのプレートの種類を使っている消耗品の種類（コードで決めた順）。</summary>
    private ConsumableKind[] PlateTypeUsers(PlateTypeId plateType) =>
        [.. ConsumableKind.All.Where(kind => _kinds.TryGetValue(kind, out var settings) && settings.Carriage is PlateCarriage plate && plate.Plate == plateType)];

    /// <summary>品種が使われているか（消耗品の記録にあるか、ストッカーの設定で1個以上にしている装置がある）。</summary>
    private bool IsVarietyInUse(VarietyId variety) =>
        _consumables.Values.Any(c => c.Variety == variety)
        || _settings.Values.Any(setting => setting.Includes(variety));

    /// <summary>ロックの中で構成を変え、保存したら在庫が変わったことを知らせる（保存はロックの中で、知らせるのはロックの外で）。</summary>
    private async Task<ConfigurationChangeResult> ChangeConfigurationAsync(
        string correlationId, Func<ConfigurationChangeResult> change, CancellationToken cancellationToken)
    {
        var result = await LockedAsync(change, cancellationToken).ConfigureAwait(false);
        if (result == ConfigurationChangeResult.Saved)
        {
            await PublishStockChangedAsync($"configuration:{correlationId}", cancellationToken).ConfigureAwait(false);
        }

        return result;
    }
}
