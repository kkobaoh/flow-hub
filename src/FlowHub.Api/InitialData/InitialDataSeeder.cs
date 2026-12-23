using System.Text.Json;
using System.Text.Json.Serialization;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Infrastructure;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Infrastructure;
using Microsoft.Extensions.Logging;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.InitialData;

/// <summary>
/// 開発用の初期データを読めないか、中身が正しくない。起動を止める。
/// </summary>
public sealed class InitialDataException : Exception
{
    public InitialDataException()
    {
    }

    public InitialDataException(string message)
        : base(message)
    {
    }

    public InitialDataException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// 開発用の初期データ（JSON ファイル）を DB に入れる（docs/development.md「初期データ」）。
/// マップ、交通整理、配車、消耗品の管理の4つの DB がすべて空のときだけ、まとめて入れる。
/// 入れる前に全体を確かめ、ファイルがないか中身が正しくなければ、何も入れずにログに出して <see cref="InitialDataException"/> を投げる。
/// </summary>
internal static partial class InitialDataSeeder
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>4つの DB がすべて空なら、初期データを入れる。入れたら true。</summary>
    public static async Task<bool> SeedIfEmptyAsync(
        string path,
        IMapEditor map,
        ITrafficStore traffic,
        IDispatchingRegistry dispatching,
        IEquipmentRegistry devices,
        IConsumablesStore consumables,
        IWorkSettings works,
        MapValidationOptions mapValidation,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(traffic);
        ArgumentNullException.ThrowIfNull(dispatching);
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(consumables);
        ArgumentNullException.ThrowIfNull(works);

        var empty = map.Current is NoPublishedMap
            && await traffic.IsEmptyAsync(cancellationToken).ConfigureAwait(false)
            && await dispatching.IsEmptyAsync(cancellationToken).ConfigureAwait(false)
            && devices.ListDevices().Count == 0
            && devices.ListStations().Count == 0
            && works.Sizes().Count == 0
            && works.FrameTypes().Count == 0
            && works.DeviceSettings().Count == 0
            && works.Loaders().Count == 0
            && works.Recipes().Count == 0
            && await consumables.IsEmptyAsync(cancellationToken).ConfigureAwait(false);
        if (!empty)
        {
            return false;
        }

        var data = Prepare(path, mapValidation, logger);

        map.Publish(data.Map);
        foreach (var type in data.AgvTypes)
        {
            if (await traffic.AddAgvTypeAsync(new AgvTypeSettings(type.Id, type.Name, type.Motion, type.CanTravelSpecialTransfer), cancellationToken).ConfigureAwait(false) != AgvTypeSaveResult.Saved)
            {
                throw new InvalidDataException($"初期データの AGV の種類 {type.Id} の ID か名前が、ほかの種類と重なっています。");
            }

            await dispatching.AddAgvTypeAsync(type.Id, ChargeOf(type.GoChargeBelowPercent), ChargeOf(type.ResumeAtPercent), cancellationToken).ConfigureAwait(false);
        }

        foreach (var agv in data.Agvs)
        {
            await traffic.AddAgvAsync(agv.Id, agv.Type, cancellationToken).ConfigureAwait(false);
            await dispatching.AddAgvAsync(agv.Id, agv.Type, agv.Carrier, cancellationToken).ConfigureAwait(false);
        }

        var configuration = data.Consumables;
        foreach (var processType in configuration.ProcessTypes)
        {
            await consumables.AddProcessTypeAsync(processType, cancellationToken).ConfigureAwait(false);
        }

        foreach (var plateType in configuration.PlateTypes)
        {
            await consumables.AddPlateTypeAsync(plateType, cancellationToken).ConfigureAwait(false);
        }

        foreach (var kind in configuration.Kinds)
        {
            await consumables.AddKindAsync(kind, cancellationToken).ConfigureAwait(false);
        }

        foreach (var variety in configuration.Varieties)
        {
            await consumables.AddVarietyAsync(variety.Variety, variety.Kind, cancellationToken).ConfigureAwait(false);
        }

        // 装置とステーションは、先に登録（Equipment）へ入れ、そのあと消耗品の設定を入れる
        var devicePanels = configuration.Devices.Select(d => d.TransferPanel).Concat(configuration.Stations.Select(s => s.TransferPanel)).ToHashSet();
        foreach (var device in configuration.Devices)
        {
            var registered = await devices.AddAsync(new DeviceRegistration(device.Id, device.TransferPanel, data.DeviceKinds[device.Id]), devicePanels, cancellationToken).ConfigureAwait(false);
            if (registered != RegistrationResult.Saved)
            {
                throw new InvalidDataException($"初期データの装置 {device.Id} を、装置の登録に入れられませんでした（{registered}）。受け渡しパネルが、ほかの装置やステーションと重なっていないか確かめてください。");
            }

            await consumables.AddDeviceAsync(device, cancellationToken).ConfigureAwait(false);
        }

        foreach (var station in configuration.Stations)
        {
            var registered = await devices.AddAsync(new StationRegistration(station.Id, station.TransferPanel), devicePanels, cancellationToken).ConfigureAwait(false);
            if (registered != RegistrationResult.Saved)
            {
                throw new InvalidDataException($"初期データのステーション {station.Id} を、ステーションの登録に入れられませんでした（{registered}）。受け渡しパネルが、ほかの装置やステーションと重なっていないか確かめてください。");
            }

            await consumables.AddStationAsync(station, cancellationToken).ConfigureAwait(false);
        }

        foreach (var setting in configuration.StockerSettings)
        {
            consumables.SaveStockerSetting(setting.Device, setting.Counts, setting.Priorities, setting.Places);
        }

        if (configuration.PlateCarrier is PlateCarrierSet { Carrier: var plateCarrier })
        {
            consumables.SavePlateCarrier(plateCarrier);
        }

        foreach (var arrival in configuration.ExpectedArrivals)
        {
            consumables.AddExpectedArrival(arrival.Consumable, arrival.Variety);
        }

        foreach (var size in data.WorkSizes)
        {
            await works.AddSizeAsync(size, cancellationToken).ConfigureAwait(false);
        }

        foreach (var frameType in data.FrameTypes)
        {
            await works.AddFrameTypeAsync(frameType, cancellationToken).ConfigureAwait(false);
        }

        foreach (var setting in data.DeviceWorkSettings)
        {
            Ensure(await works.AddDeviceSettingAsync(setting, cancellationToken).ConfigureAwait(false), $"装置 {setting.Device} のワークの設定");
        }

        var transferPanels = data.Map.Panels.Where(p => p.Type is PanelType.Transfer).Select(p => p.Id).ToHashSet();
        foreach (var (registration, setting) in data.Loaders)
        {
            Ensure(
                await works.AddLoaderAsync(registration, setting, transferPanels, cancellationToken).ConfigureAwait(false),
                $"ローダー {registration.SerialNumber}（受け渡しパネルが、ほかの装置・ステーション・ローダーと重なっていないか確かめてください）");
        }

        foreach (var recipe in data.Recipes)
        {
            var saved = await works.AddRecipeAsync(recipe, cancellationToken).ConfigureAwait(false);
            if (saved.Change != RecipeChange.Saved)
            {
                throw new InvalidDataException($"初期データのレシピ {recipe.Id} を入れられませんでした（{saved.Change}：{string.Join("、", saved.Problems)}）。工程の装置にワークの設定があり、形がつながるか確かめてください。");
            }
        }

        foreach (var (form, carrier) in data.WorkCarriers)
        {
            Ensure(await works.SetCarrierAsync(form, carrier, cancellationToken).ConfigureAwait(false), $"{form} のワークを運ぶキャリアの種類");
        }

        LogSeeded(logger, path);
        return true;
    }

    /// <summary>ワークの設定を入れられなかったら、起動を止める。</summary>
    private static void Ensure(WorkSettingChangeResult result, string what)
    {
        if (result != WorkSettingChangeResult.Saved)
        {
            throw new InvalidDataException($"初期データの {what} を入れられませんでした（{result}）。");
        }
    }

    /// <summary>読んで、全体を確かめる。正しくなければ、ログに出して投げる。</summary>
    private static SeedData Prepare(string path, MapValidationOptions mapValidation, ILogger logger)
    {
        var errors = new List<string>();
        SeedData? data = null;
        try
        {
            var file = JsonSerializer.Deserialize<InitialDataFile>(File.ReadAllText(path), JsonOptions)
                ?? throw new JsonException("中身がありません。");
            data = Validate(file, mapValidation, errors);
        }
        catch (IOException exception)
        {
            errors.Add($"ファイルを読めません：{exception.Message}");
        }
        catch (UnauthorizedAccessException exception)
        {
            errors.Add($"ファイルを読めません：{exception.Message}");
        }
        catch (JsonException exception)
        {
            errors.Add($"JSON として読めません：{exception.Message}");
        }

        if (errors.Count > 0 || data is null)
        {
            var message = $"初期データ {path} を入れられません。{Environment.NewLine}{string.Join(Environment.NewLine, errors)}";
            LogInvalid(logger, message);
            throw new InitialDataException(message);
        }

        return data;
    }

    /// <summary>中身を確かめて、入れる形にする。正しくないところは errors に足す。</summary>
    private static SeedData? Validate(InitialDataFile file, MapValidationOptions mapValidation, List<string> errors)
    {
        // ---- マップ ----
        MapSnapshot? map = null;
        if (file.Map is null)
        {
            errors.Add("map がありません。");
        }
        else
        {
            var panels = Each(file.Map.Panels, errors, "パネル", p => new Panel(new PanelId(p.Id), p.Type, p.ChargingPin)
            {
                CarrierLoweringHeading = p.CarrierLoweringHeading is { } heading ? LoweringHeading.At(new Heading(heading)) : LoweringHeading.None,
            });
            var connections = Each(file.Map.Connections, errors, "つながり", c => new Connection(new PanelId(c.From), new PanelId(c.To), c.DistanceMm, new Heading(c.Heading), c.OneWay));
            var placements = Each(file.Map.Panels, errors, "パネルの位置", p => KeyValuePair.Create(new PanelId(p.Id), Placement(p)));
            if (file.Map.PanelSizeMm is not { } panelSize)
            {
                errors.Add("map.panelSizeMm（パネルの一辺の長さ）がありません。");
            }
            else
            {
                var drawing = Each([panelSize], errors, "map.panelSizeMm", size => new MapDrawing(size, new Dictionary<PanelId, PanelPlacement>(placements))).FirstOrDefault();
                if (drawing is not null)
                {
                    var result = MapSnapshot.Create(panels, connections, mapValidation, drawing);
                    errors.AddRange(result.Errors.Select(e => $"マップ：{e.Message}"));
                    map = result.IsValid ? result.Snapshot : null;
                }
            }
        }

        bool IsTransferPanel(PanelId panel) => map?.Panels.Any(p => p.Id == panel && p.IsTransfer) ?? false;

        // ---- AGV ----
        var agvTypes = Each(file.AgvTypes, errors, "AGV の種類", t =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(t.Id, "id");
            var motion = new AgvMotion(t.ForwardSpeedMmPerSecond, t.BackwardSpeedMmPerSecond, t.RotationSpeedDegreesPerSecond);
            var goBelow = t.GoChargeBelowPercent ?? ChargingDefaults.InitialGoChargeBelowPercent;
            var resumeAt = t.ResumeAtPercent ?? ChargingDefaults.InitialResumeAtPercent;
            if (goBelow is < 0 or > 100 || resumeAt is < 0 or > 100 || goBelow >= resumeAt)
            {
                throw new ArgumentException($"充電の設定値（充電に向かう値 {goBelow}%、割り当てに戻す値 {resumeAt}%）が正しくありません。");
            }

            return new AgvTypeSeed(t.Id, string.IsNullOrWhiteSpace(t.Name) ? t.Id : t.Name, motion, t.GoChargeBelowPercent, t.ResumeAtPercent, t.CanTravelSpecialTransfer);
        });
        Unique(agvTypes.Select(t => t.Id), errors, "AGV の種類");

        var agvs = Each(file.Agvs, errors, "AGV", a =>
        {
            if (!agvTypes.Any(t => t.Id == a.Type))
            {
                throw new ArgumentException($"AGV {a.SerialNumber} の種類 {a.Type} がありません。");
            }

            return new AgvSeed(new AgvSerialNumber(a.SerialNumber), a.Type, new CarrierTypeId(a.Carrier));
        });
        Unique(agvs.Select(a => a.Id.Value), errors, "AGV");

        // ---- 消耗品の管理 ----
        var consumables = file.Consumables ?? new ConsumablesData();
        var processTypes = Each(consumables.ProcessTypes, errors, "加工の種類", p => new ProcessTypeId(p.Id));
        Unique(processTypes.Select(p => p.Value), errors, "加工の種類");

        var plateTypes = Each(consumables.PlateTypes, errors, "プレートの種類", p => new PlateTypeSettings(new PlateTypeId(p.Id), p.Capacity));
        Unique(plateTypes.Select(p => p.Id.Value), errors, "プレートの種類");

        var kinds = Each(consumables.Kinds, errors, "消耗品の種類", k =>
        {
            var kind = ConsumableKind.FromId(k.Kind);
            var processType = new ProcessTypeId(k.ProcessType);
            if (!processTypes.Contains(processType))
            {
                throw new ArgumentException($"消耗品の種類 {k.Kind} の加工の種類 {k.ProcessType} がありません。");
            }

            KindCarriage carriage = (k.Plate, k.Carrier, k.Capacity) switch
            {
                ({ } plate, null, null) when plateTypes.Any(p => p.Id.Value == plate) => new PlateCarriage(new PlateTypeId(plate)),
                ({ } plate, null, null) => throw new ArgumentException($"消耗品の種類 {k.Kind} のプレートの種類 {plate} がありません。"),
                (null, { } carrier, { } capacity) => new CarrierCarriage(new CarrierTypeId(carrier), capacity),
                _ => throw new ArgumentException($"消耗品の種類 {k.Kind} には、plate か、carrier と capacity のどちらかを書いてください。"),
            };
            return new ConsumableKindSettings(kind, processType, carriage);
        });
        Unique(kinds.Select(k => k.Kind.Id), errors, "消耗品の種類");

        var varieties = Each(consumables.Varieties, errors, "品種", v =>
        {
            var kind = ConsumableKind.FromId(v.Kind);
            return kinds.Any(k => k.Kind == kind)
                ? new VarietyConfiguration(new VarietyId(v.Id), kind)
                : throw new ArgumentException($"品種 {v.Id} の消耗品の種類 {v.Kind} の設定がありません。");
        });
        Unique(varieties.Select(v => v.Variety.Value), errors, "品種");
        bool HasVariety(VarietyId variety) => varieties.Any(v => v.Variety == variety);

        var devices = Each(consumables.Devices, errors, "装置", d =>
        {
            var panel = new PanelId(d.TransferPanel);
            return IsTransferPanel(panel)
                ? new DeviceLayout(new DeviceSerialNumber(d.SerialNumber), panel, d.SlotsPerStocker, d.PlatePlaces) { SlotRanks = d.SlotRanks.ToDictionary(r => new SlotRef(r.Stocker, r.Slot), r => r.Rank) }
                : throw new ArgumentException($"装置 {d.SerialNumber} の受け渡しパネル {d.TransferPanel} が、マップの受け渡しパネルにありません。");
        });
        Unique(devices.Select(d => d.Id.Value), errors, "装置");

        // 装置の種類：書いてあればそれ、なければシリアルナンバーの先頭の2文字。形が違って読めなければ、書いてもらう
        var deviceKinds = Each(consumables.Devices, errors, "装置の種類", d =>
        {
            var serial = new DeviceSerialNumber(d.SerialNumber);
            if (!string.IsNullOrWhiteSpace(d.Kind))
            {
                return (Serial: serial, Kind: new DeviceKind(d.Kind));
            }

            return DeviceKind.DefaultFor(serial) is DefaultDeviceKind { Kind: var kind }
                ? (Serial: serial, Kind: kind)
                : throw new ArgumentException($"装置 {d.SerialNumber} の装置の種類（kind）を書いてください（シリアルナンバーの形が違うので、先頭の2文字を既定の値にできません）。");
        });

        var stations = Each(consumables.Stations, errors, "ステーション", s =>
        {
            var panel = new PanelId(s.TransferPanel);
            return IsTransferPanel(panel)
                ? new StationLayout(new StationSerialNumber(s.SerialNumber), panel, [.. s.Kinds.Select(ConsumableKind.FromId)])
                : throw new ArgumentException($"ステーション {s.SerialNumber} の受け渡しパネル {s.TransferPanel} が、マップの受け渡しパネルにありません。");
        });
        Unique(stations.Select(s => s.Id.Value), errors, "ステーション");

        var stockerSettings = Each(consumables.StockerSettings, errors, "ストッカーの設定", s =>
        {
            var device = new DeviceSerialNumber(s.DeviceSerialNumber);
            if (!devices.Any(d => d.Id == device))
            {
                throw new ArgumentException($"ストッカーの設定の装置 {s.DeviceSerialNumber} がありません。");
            }

            var counts = s.Counts.ToDictionary(pair => new VarietyId(pair.Key), pair => pair.Value);
            foreach (var (variety, count) in counts)
            {
                if (!HasVariety(variety) || count < 0)
                {
                    throw new ArgumentException($"装置 {s.DeviceSerialNumber} のストッカーの設定の品種 {variety}（{count} 本）が正しくありません。");
                }
            }

            var platePlaces = devices.Single(d => d.Id == device).PlatePlaces;
            var places = s.Places.ToDictionary(
                p => p.Place >= 1 && p.Place <= platePlaces ? p.Place : throw new ArgumentException($"装置 {s.DeviceSerialNumber} に、置き場所 {p.Place} はありません。"),
                p => new PlatePlaceSetting(p.Counts.ToDictionary(
                    pair => HasVariety(new VarietyId(pair.Key)) ? new VarietyId(pair.Key) : throw new ArgumentException($"装置 {s.DeviceSerialNumber} の置き場所 {p.Place} の品種 {pair.Key} がありません。"),
                    pair => pair.Value)));
            return new StockerSettingConfiguration(device, counts) { Places = places };
        });
        Unique(stockerSettings.Select(s => s.Device.Value), errors, "ストッカーの設定の装置");

        var arrivals = Each(consumables.ExpectedArrivals, errors, "入庫の予定", a =>
        {
            var variety = new VarietyId(a.Variety);
            return HasVariety(variety)
                ? new ExpectedArrival(new ConsumableId(a.Consumable), variety)
                : throw new ArgumentException($"入庫の予定 {a.Consumable} の品種 {a.Variety} がありません。");
        });
        Unique(arrivals.Select(a => a.Consumable.Value), errors, "入庫の予定の消耗品");

        // ---- ワークの設定 ----
        var workSizes = Each(file.Works?.Sizes ?? [], errors, "ワークのサイズ", s => new WorkSizeId(s));
        Unique(workSizes.Select(s => s.Value), errors, "ワークのサイズ");
        var frameTypes = Each(file.Works?.FrameTypes ?? [], errors, "フレームの種類", f => new FrameTypeId(f));
        Unique(frameTypes.Select(f => f.Value), errors, "フレームの種類");

        // 装置のワークの設定は、消耗品の装置（装置の登録に入れるもの）にだけ書ける
        var deviceWorkSettings = Each(file.Works?.Devices ?? [], errors, "装置のワークの設定", d =>
        {
            var device = new DeviceSerialNumber(d.DeviceSerialNumber);
            return devices.Any(x => x.Id == device)
                ? new DeviceWorkSetting(device, d.Input, d.Output, d.Capacity)
                : throw new ArgumentException($"装置のワークの設定の装置 {d.DeviceSerialNumber} が、consumables.devices にありません。");
        });
        Unique(deviceWorkSettings.Select(d => d.Device.Value), errors, "装置のワークの設定の装置");

        var loaders = Each(file.Works?.Loaders ?? [], errors, "ローダー", l =>
        {
            var panel = new PanelId(l.TransferPanel);
            var serial = new LoaderSerialNumber(l.SerialNumber);
            var kind = !string.IsNullOrWhiteSpace(l.Kind) ? new LoaderKind(l.Kind)
                : LoaderKind.TryDefaultFor(serial, out var prefix) ? prefix
                : throw new ArgumentException($"ローダー {l.SerialNumber} のローダーの種類（kind）を書いてください（シリアルナンバーの形が違うので、先頭の2文字を既定の値にできません）。");
            return IsTransferPanel(panel)
                ? (new LoaderRegistration(serial, panel, kind), new LoaderWorkSetting(l.Input, l.Output, l.Capacity))
                : throw new ArgumentException($"ローダー {l.SerialNumber} の受け渡しパネル {l.TransferPanel} が、マップの受け渡しパネルにありません。");
        });
        Unique(loaders.Select(l => l.Item1.SerialNumber.Value), errors, "ローダー");

        // 工程の装置にワークの設定があるか、形がつながるかは、入れるときにワークの管理が確かめる
        var recipes = Each(file.Works?.Recipes ?? [], errors, "レシピ", r => new Recipe(
            new RecipeId(r.Id),
            [.. r.Steps.Select(step => new RecipeStep([.. step.Select(s => new RecipeStepDevice(new DeviceSerialNumber(s.Device), new DeviceDataName(s.Data)))]))]));
        Unique(recipes.Select(r => r.Id.Value), errors, "レシピ");

        var workCarriers = Each(file.Works?.Carriers ?? [], errors, "ワークを運ぶキャリアの種類", c =>
            Enum.IsDefined(c.Key) ? (c.Key, new CarrierTypeId(c.Value)) : throw new ArgumentException($"知らないワークの形です（{c.Key}）。"));

        return map is null || errors.Count > 0
            ? null
            : new SeedData(
                map,
                agvTypes,
                agvs,
                new ConsumablesConfiguration(devices, stations, processTypes, varieties, stockerSettings, arrivals)
                {
                    Kinds = kinds,
                    PlateTypes = plateTypes,
                    PlateCarrier = string.IsNullOrWhiteSpace(consumables.PlateCarrier) ? PlateCarrier.NotSet : PlateCarrier.Of(new CarrierTypeId(consumables.PlateCarrier)),
                })
            {
                DeviceKinds = deviceKinds.GroupBy(k => k.Serial).ToDictionary(g => g.Key, g => g.First().Kind),
                WorkSizes = workSizes,
                FrameTypes = frameTypes,
                DeviceWorkSettings = deviceWorkSettings,
                Loaders = loaders,
                Recipes = recipes,
                WorkCarriers = workCarriers,
            };
    }

    /// <summary>要素ごとに作る。作れなかったもの（ID が空、値が範囲外など）は errors に足して飛ばす。</summary>
    /// <summary>パネルの描き方。列と行は必ず書く。</summary>
    private static PanelPlacement Placement(PanelData panel)
    {
        if (panel.Column is not { } column || panel.Row is not { } row)
        {
            throw new ArgumentException($"パネル {panel.Id} の column（列）か row（行）がありません。", nameof(panel));
        }

        return new PanelPlacement(
            new GridPosition(column, row),
            panel.CrossOffset is { } offset ? new CrossOffset(offset.EastMm, offset.SouthMm) : CrossOffset.None,
            panel.Outline is { } o ? new Outline(o.XMm, o.YMm, o.WidthMm, o.HeightMm) : PanelOutline.None);
    }

    private static List<TResult> Each<TSource, TResult>(IEnumerable<TSource> items, List<string> errors, string what, Func<TSource, TResult> create)
    {
        var results = new List<TResult>();
        var index = 0;
        foreach (var item in items)
        {
            index++;
            try
            {
                results.Add(create(item));
            }
            catch (ArgumentException exception)
            {
                errors.Add($"{what}（{index} 番目）：{exception.Message}");
            }
        }

        return results;
    }

    private static void Unique(IEnumerable<string> ids, List<string> errors, string what) =>
        errors.AddRange(ids.GroupBy(id => id, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => $"{what}の ID {g.Key} が重なっています。"));

    private sealed record AgvTypeSeed(string Id, string Name, AgvMotion Motion, int? GoChargeBelowPercent, int? ResumeAtPercent, bool CanTravelSpecialTransfer);

    private sealed record AgvSeed(AgvSerialNumber Id, string Type, CarrierTypeId Carrier);

    private sealed record SeedData(MapSnapshot Map, IReadOnlyList<AgvTypeSeed> AgvTypes, IReadOnlyList<AgvSeed> Agvs, ConsumablesConfiguration Consumables)
    {
        /// <summary>装置ごとの、装置の種類（装置の登録に入れる）。</summary>
        public Dictionary<DeviceSerialNumber, DeviceKind> DeviceKinds { get; init; } = [];

        /// <summary>ワークのサイズ。</summary>
        public IReadOnlyList<WorkSizeId> WorkSizes { get; init; } = [];

        /// <summary>フレームの種類。</summary>
        public IReadOnlyList<FrameTypeId> FrameTypes { get; init; } = [];

        /// <summary>装置のワークの設定。</summary>
        public IReadOnlyList<DeviceWorkSetting> DeviceWorkSettings { get; init; } = [];

        /// <summary>ローダー（登録とワークの設定）。</summary>
        public IReadOnlyList<(LoaderRegistration Registration, LoaderWorkSetting Setting)> Loaders { get; init; } = [];

        public IReadOnlyList<Recipe> Recipes { get; init; } = [];

        /// <summary>ワークの形ごとの、運ぶキャリアの種類。</summary>
        public IReadOnlyList<(WorkForm Form, CarrierTypeId Carrier)> WorkCarriers { get; init; } = [];
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "DB が空なので、初期データ {Path} を入れました。")]
    private static partial void LogSeeded(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Error, Message = "{Message}")]
    private static partial void LogInvalid(ILogger logger, string message);

    /// <summary>初期データの充電の値（書いていなければ、既定値）。</summary>
    private static ChargePercent ChargeOf(int? percent) => percent is { } value ? ChargePercent.Of(value) : ChargePercent.Default;
}
