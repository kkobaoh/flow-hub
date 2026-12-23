using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>画面の構成の画面へ送るもとになる、消耗品の構成とワークの設定（サイズ、フレームの種類）。</summary>
internal sealed record ScreenConfiguration(ConsumablesConfigurationView Consumables, IReadOnlyList<WorkSizeId> WorkSizes, IReadOnlyList<FrameTypeId> FrameTypes)
{
    /// <summary>装置のワークの設定（装置のシリアルナンバーの順）。</summary>
    public IReadOnlyList<DeviceWorkSetting> DeviceWorkSettings { get; init; } = [];

    /// <summary>ローダー（シリアルナンバーの順）。</summary>
    public IReadOnlyList<LoaderEntry> Loaders { get; init; } = [];

    /// <summary>レシピ（名前の順）。</summary>
    public IReadOnlyList<Recipe> Recipes { get; init; } = [];

    /// <summary>フレームに載っているワークを運ぶキャリアの種類。</summary>
    public WorkCarrier FramedCarrier { get; init; } = WorkCarrier.NotSet;

    /// <summary>そのまま搬送するワークを運ぶキャリアの種類。</summary>
    public WorkCarrier BareCarrier { get; init; } = WorkCarrier.NotSet;

    /// <summary>入庫したワークに指定するのはだれか。</summary>
    public DesignationSource DesignationSource { get; init; } = DesignationSource.Screen;

    /// <summary>ワークの中身を、だれが持つか（上位が持つなら、レシピの一覧と、入庫の指定をするもとを、画面へ送らない）。</summary>
    public WorkContentsHolder WorkContents { get; init; } = WorkContentsHolder.System;

    /// <summary>入庫の指定をするもとに「上位」を、画面から選べるか。</summary>
    public UpstreamDesignationChoice UpstreamDesignation { get; init; } = UpstreamDesignationChoice.Selectable;

    /// <summary>タブごとの版（2人が同時に保存したら、あとを断るため。<see cref="SettingsRevisions"/>）。</summary>
    public TabRevisions Revisions { get; init; } = TabRevisions.Empty;

    public bool Equals(ScreenConfiguration? other) =>
        other is not null
        && Consumables.Equals(other.Consumables)
        && WorkSizes.SequenceEqual(other.WorkSizes)
        && FrameTypes.SequenceEqual(other.FrameTypes)
        && DeviceWorkSettings.SequenceEqual(other.DeviceWorkSettings)
        && Loaders.SequenceEqual(other.Loaders)
        && Recipes.SequenceEqual(other.Recipes)
        && FramedCarrier == other.FramedCarrier
        && BareCarrier == other.BareCarrier
        && DesignationSource == other.DesignationSource
        && WorkContents == other.WorkContents
        && UpstreamDesignation == other.UpstreamDesignation
        && Revisions == other.Revisions;

    public override int GetHashCode() => HashCode.Combine(Consumables, WorkSizes.Count, FrameTypes.Count);
}

/// <summary>
/// 画面へ送る、消耗品の構成（消耗品の構成の画面の、加工の種類、消耗品の種類、プレートの種類、品種、装置、ステーション）。変わるたびに番号を進める。
/// </summary>
/// <param name="Version">様子の番号。1から始まり、変わるたびに1つ進む。</param>
/// <param name="ProcessTypes">加工の種類の ID（ID の順）。</param>
/// <param name="Kinds">消耗品の種類（コードで決めた順）と、その設定。</param>
/// <param name="PlateTypes">プレートの種類（ID の順）。</param>
/// <param name="Varieties">品種（ID の順）。</param>
/// <param name="Devices">装置（ID の順）。</param>
/// <param name="Stations">ステーション（ID の順）。</param>
internal sealed record ConfigurationSnapshot(
    long Version,
    IReadOnlyList<string> ProcessTypes,
    IReadOnlyList<KindConfigurationView> Kinds,
    IReadOnlyList<PlateTypeConfigurationView> PlateTypes,
    IReadOnlyList<VarietyView> Varieties,
    IReadOnlyList<DeviceConfigurationWire> Devices,
    IReadOnlyList<StationConfigurationWire> Stations)
{
    public bool LocationsOnly { get; init; }

    /// <summary>ステーションの選び方（<c>nearest</c>：装置から近い順、<c>oldest</c>：古いものから）。</summary>
    public string StationSelection { get; init; } = "nearest";

    /// <summary>プレートを運ぶキャリアの種類（まだ決めていなければ null）。</summary>
    public string? PlateCarrier { get; init; }

    /// <summary>ワークのサイズ（名前の順）。</summary>
    public IReadOnlyList<string> WorkSizes { get; init; } = [];

    /// <summary>フレームの種類（名前の順）。</summary>
    public IReadOnlyList<string> FrameTypes { get; init; } = [];

    /// <summary>装置のワークの設定（装置のシリアルナンバーの順）。</summary>
    public IReadOnlyList<DeviceWorkSettingWire> DeviceWorkSettings { get; init; } = [];

    /// <summary>ローダー（シリアルナンバーの順）。</summary>
    public IReadOnlyList<LoaderWire> Loaders { get; init; } = [];

    /// <summary>レシピ（名前の順）。</summary>
    public IReadOnlyList<RecipeWire> Recipes { get; init; } = [];

    /// <summary>フレームに載っているワークを運ぶキャリアの種類（まだ決めていなければ null）。</summary>
    public string? FramedWorkCarrier { get; init; }

    /// <summary>そのまま搬送するワークを運ぶキャリアの種類（まだ決めていなければ null）。</summary>
    public string? BareWorkCarrier { get; init; }

    /// <summary>
    /// 入庫したワークに指定するのはだれか（<c>screen</c> か <c>upstream</c>）。ワークの中身を上位が持つので送らないときは <c>heldByHost</c>
    /// （そのとき、レシピの一覧も空で送る）。
    /// </summary>
    public string WorkDesignationSource { get; init; } = "screen";

    /// <summary>
    /// 入庫の指定をするもとに「上位」を選べるか（<c>selectable</c>：選べる、<c>noHostLink</c>：上位とつながないインテグレーテッドなので、選べない）。
    /// 上位と連携していて、入庫の指定をするもとを送らないとき（<c>heldByHost</c>）は、<c>selectable</c>（画面は、レシピのタブを出さない）。
    /// </summary>
    public string UpstreamDesignation { get; init; } = "selectable";

    /// <summary>タブごとの版（タブの名前 → 版）。画面は、編集を始めたときの版を添えて保存する（docs/domain/system.md「設定を2人が同時に保存したとき」）。</summary>
    public IReadOnlyDictionary<string, string> Revisions { get; init; } = TabRevisions.Empty.Tokens;

    public static ConfigurationSnapshot From(long version, ScreenConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var common = From(version, configuration.Consumables) with
        {
            Revisions = configuration.Revisions.Tokens,
            WorkSizes = [.. configuration.WorkSizes.Select(s => s.Value)],
            FrameTypes = [.. configuration.FrameTypes.Select(f => f.Value)],
            DeviceWorkSettings = [.. configuration.DeviceWorkSettings.Select(d => new DeviceWorkSettingWire(
                d.Device.Value, WorkSettingsEndpoints.FormText(d.Input), WorkSettingsEndpoints.FormText(d.Output), d.Capacity))],
            Loaders = [.. configuration.Loaders.Select(LoaderWire.From)],
            FramedWorkCarrier = CarrierText(configuration.FramedCarrier),
            BareWorkCarrier = CarrierText(configuration.BareCarrier),
        };
        return configuration.WorkContents switch
        {
            WorkContentsHolder.System => common with
            {
                Recipes = [.. configuration.Recipes.Select(RecipeWire.From)],
                WorkDesignationSource = SourceText(configuration.DesignationSource),
                UpstreamDesignation = configuration.UpstreamDesignation switch
                {
                    UpstreamDesignationChoice.Selectable => "selectable",
                    UpstreamDesignationChoice.NoHostLink => "noHostLink",
                    _ => throw new InvalidOperationException($"知らない、「上位」を選べるかです（{configuration.UpstreamDesignation}）。"),
                },
            },

            // 上位が持つ：レシピの一覧と、入庫の指定をするもとは、送らない（運ぶために要る設定＝装置のワークの設定、ローダー、キャリアの種類は送る）
            WorkContentsHolder.Host => common with { Recipes = [], WorkDesignationSource = WorksSnapshot.HeldByHost },
            _ => throw new InvalidOperationException($"知らない、ワークの中身を持つ相手です（{configuration.WorkContents}）。"),
        };
    }

    /// <summary>画面へ送る、入庫の指定をするもと。</summary>
    internal static string SourceText(DesignationSource source) => source switch
    {
        DesignationSource.Screen => "screen",
        DesignationSource.Upstream => "upstream",
        _ => throw new ArgumentOutOfRangeException(nameof(source), source, "知らない、入庫の指定をするもとです。"),
    };

    private static string? CarrierText(WorkCarrier carrier) => carrier switch
    {
        WorkCarrierSet set => set.Carrier.Value,
        WorkCarrierNotSet => null,
        _ => throw new ArgumentOutOfRangeException(nameof(carrier), carrier, "知らないワークのキャリアの設定です。"),
    };

    public static ConfigurationSnapshot From(long version, ConsumablesConfigurationView configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return new ConfigurationSnapshot(
            version,
            [.. configuration.ProcessTypes.Select(p => p.Value)],
            [.. configuration.Kinds.Select(KindConfigurationView.From)],
            [.. configuration.PlateTypes.Select(p => new PlateTypeConfigurationView(p.Settings.Id.Value, p.Settings.Capacity, [.. p.UsedBy.Select(k => k.Id)])
            {
                EmptyPlates = [.. p.EmptyPlates.Select(e => new EmptyPlatesView(e.Station.Value, e.Count))],
            })],
            [.. configuration.Varieties.Select(v => new VarietyView(
                v.Variety.Value,
                v.Kind.Id,
                [.. v.ExpectedIds.Select(id => id.Value)],
                [.. v.StockedIds.Select(id => id.Value)],
                v.InUse))],
            [.. configuration.Devices.Select(d => new DeviceConfigurationWire(
                d.Device.Value,
                d.TransferPanel.Value,
                [.. d.SlotsPerStocker],
                [.. d.OccupiedSlots.Select(s => new SlotView(s.Stocker, s.Slot))],
                d.InUse)
            {
                Ranks = [.. d.SlotRanks.OrderBy(pair => pair.Key).Select(pair => new SlotRankView(pair.Key.Stocker, pair.Key.Slot, pair.Value))],
                PlatePlaces = d.PlatePlaces,
                Kind = d.Registration is RegisteredDevice { Registration.Kind: var kind } ? kind.Value : "",
            })],
            [.. configuration.Stations.Select(s => new StationConfigurationWire(s.Station.Value, s.TransferPanel.Value, s.InUse) { Kinds = [.. s.Kinds.Select(k => k.Id)] })])
        {
            StationSelection = configuration.StationSelection switch
            {
                StationSelectionRule.Nearest => "nearest",
                StationSelectionRule.Oldest => "oldest",
                _ => throw new ArgumentOutOfRangeException(nameof(configuration), configuration.StationSelection, "知らないステーションの選び方です。"),
            },
            PlateCarrier = configuration.PlateCarrier switch
            {
                PlateCarrierSet set => set.Carrier.Value,
                PlateCarrierNotSet => null,
                _ => throw new ArgumentOutOfRangeException(nameof(configuration), configuration.PlateCarrier, "知らないプレートのキャリアの設定です。"),
            },
        };
    }

    public bool Equals(ConfigurationSnapshot? other) =>
        other is not null
        && Version == other.Version
        && ProcessTypes.SequenceEqual(other.ProcessTypes)
        && Kinds.SequenceEqual(other.Kinds)
        && PlateTypes.SequenceEqual(other.PlateTypes)
        && Varieties.SequenceEqual(other.Varieties)
        && Devices.SequenceEqual(other.Devices)
        && Stations.SequenceEqual(other.Stations)
        && StationSelection == other.StationSelection
        && PlateCarrier == other.PlateCarrier
        && WorkSizes.SequenceEqual(other.WorkSizes)
        && FrameTypes.SequenceEqual(other.FrameTypes)
        && DeviceWorkSettings.SequenceEqual(other.DeviceWorkSettings)
        && Loaders.SequenceEqual(other.Loaders)
        && Recipes.SequenceEqual(other.Recipes)
        && FramedWorkCarrier == other.FramedWorkCarrier
        && BareWorkCarrier == other.BareWorkCarrier
        && WorkDesignationSource == other.WorkDesignationSource
        && UpstreamDesignation == other.UpstreamDesignation
        && new TabRevisions(Revisions) == new TabRevisions(other.Revisions);

    public override int GetHashCode() => HashCode.Combine(Version, ProcessTypes.Count, Varieties.Count);
}

/// <summary>画面へ送る、消耗品の種類と、その設定。決めていなければ、加工の種類から下は null。</summary>
/// <param name="Carriage">運び方（<c>plate</c>：プレート搬送、<c>carrier</c>：専用 AGV 搬送）。</param>
/// <param name="Plate">プレート搬送で使うプレートの種類。</param>
/// <param name="Carrier">専用 AGV 搬送のキャリアの種類。</param>
/// <param name="Capacity">専用 AGV 搬送のキャリアに入る個数。</param>
/// <param name="HasVarieties">品種があるか（あれば、加工の種類を変えられない）。</param>
internal sealed record KindConfigurationView(
    string Id, string Name, string Carriage, string? ProcessType, string? Plate, string? Carrier, int? Capacity, bool HasVarieties)
{
    public static KindConfigurationView From(ConsumableKindView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        var carriage = view.Kind switch
        {
            PlateCarriedKind => "plate",
            AgvCarriedKind => "carrier",
            _ => throw new InvalidOperationException($"知らない消耗品の種類です（{view.Kind}）。"),
        };
        var empty = new KindConfigurationView(view.Kind.Id, view.Kind.Name, carriage, null, null, null, null, view.HasVarieties);
        return view.Setup switch
        {
            KindNotSetUp => empty,
            KindSetUp { Settings: var settings } => settings.Carriage switch
            {
                PlateCarriage plate => empty with { ProcessType = settings.ProcessType.Value, Plate = plate.Plate.Value },
                CarrierCarriage carrier => empty with { ProcessType = settings.ProcessType.Value, Carrier = carrier.Carrier.Value, Capacity = carrier.Capacity },
                _ => throw new InvalidOperationException($"知らない運ぶものの設定です（{settings.Carriage}）。"),
            },
            _ => throw new InvalidOperationException($"知らない設定の様子です（{view.Setup}）。"),
        };
    }
}

/// <summary>画面へ送る、プレートの種類。</summary>
/// <param name="Capacity">1枚に載る個数。</param>
/// <param name="UsedBy">使っている消耗品の種類の ID（あれば消せない）。</param>
internal sealed record PlateTypeConfigurationView(string Id, int Capacity, IReadOnlyList<string> UsedBy)
{
    /// <summary>ステーションごとの空のプレートの枚数（ステーションの ID の順）。</summary>
    public IReadOnlyList<EmptyPlatesView> EmptyPlates { get; init; } = [];

    public bool Equals(PlateTypeConfigurationView? other) =>
        other is not null && Id == other.Id && Capacity == other.Capacity && UsedBy.SequenceEqual(other.UsedBy) && EmptyPlates.SequenceEqual(other.EmptyPlates);

    public override int GetHashCode() => HashCode.Combine(Id, Capacity);
}

/// <summary>ステーションにある空のプレートの枚数。</summary>
internal sealed record EmptyPlatesView(string StationSerialNumber, int Count);

/// <summary>画面へ送る、品種。</summary>
/// <param name="Expected">入庫の予定の ID（外せる。ID の順）。</param>
/// <param name="Stocked">消耗品の記録にある ID（外せない。ID の順）。</param>
/// <param name="Kind">消耗品の種類の ID。</param>
/// <param name="InUse">使われているか（使われていたら、消耗品の種類を変えられず、消せない）。</param>
internal sealed record VarietyView(string Id, string Kind, IReadOnlyList<string> Expected, IReadOnlyList<string> Stocked, bool InUse)
{
    /// <summary>
    /// 消耗品の閲覧がなくて、在庫にある ID を隠したか（隠した印）。隠したときは、在庫にある ID が「ない」のではなく「見せていない」（docs/screens.md「共通の認可規則」）。
    /// </summary>
    public bool StockedHidden { get; private init; }

    /// <summary>在庫にある ID を隠した品種（消耗品の閲覧がない人へ送る）。</summary>
    public VarietyView WithoutStocked() => this with { Stocked = [], StockedHidden = true };

    public bool Equals(VarietyView? other) =>
        other is not null
        && Id == other.Id
        && Kind == other.Kind
        && Expected.SequenceEqual(other.Expected)
        && Stocked.SequenceEqual(other.Stocked)
        && StockedHidden == other.StockedHidden
        && InUse == other.InUse;

    public override int GetHashCode() => HashCode.Combine(Id, Kind, InUse);
}

/// <summary>画面へ送る、装置の構成。</summary>
/// <param name="Panel">受け渡しパネル。</param>
/// <param name="Slots">ストッカーごとのスロットの数。</param>
/// <param name="Occupied">ふさがっているスロット（減らせない）。</param>
/// <param name="InUse">使われているか（使われていたら、受け渡しパネルを変えられず、消せない）。</param>
internal sealed record DeviceConfigurationWire(string SerialNumber, string Panel, IReadOnlyList<int> Slots, IReadOnlyList<SlotView> Occupied, bool InUse)
{
    /// <summary>入れるスロットの優先順位（順位を設定したスロットだけ。スロットの番号の順）。</summary>
    public IReadOnlyList<SlotRankView> Ranks { get; init; } = [];

    /// <summary>プレートの置き場所の枚数。</summary>
    public int PlatePlaces { get; init; }

    /// <summary>装置の種類（どんな加工ができるか）。装置の登録にないときは空。</summary>
    public string Kind { get; init; } = "";

    public bool Equals(DeviceConfigurationWire? other) =>
        other is not null && SerialNumber == other.SerialNumber && Panel == other.Panel && Slots.SequenceEqual(other.Slots) && Occupied.SequenceEqual(other.Occupied) && InUse == other.InUse
        && Ranks.SequenceEqual(other.Ranks) && PlatePlaces == other.PlatePlaces && Kind == other.Kind;

    public override int GetHashCode() => HashCode.Combine(SerialNumber, Panel, InUse);
}


/// <summary>画面へ送る、ステーションの構成。</summary>
/// <param name="Panel">受け渡しパネル。</param>
/// <param name="InUse">使われているか（使われていたら、受け渡しパネルを変えられず、消せない）。</param>
internal sealed record StationConfigurationWire(string SerialNumber, string Panel, bool InUse)
{
    /// <summary>扱える消耗品の種類の ID（コードで決めた順）。</summary>
    public IReadOnlyList<string> Kinds { get; init; } = [];

    public bool Equals(StationConfigurationWire? other) =>
        other is not null && SerialNumber == other.SerialNumber && Panel == other.Panel && InUse == other.InUse && Kinds.SequenceEqual(other.Kinds);

    public override int GetHashCode() => HashCode.Combine(SerialNumber, Panel, InUse);
}

/// <summary>画面へ送る、装置のワークの設定。形は <c>framed</c> か <c>bare</c>。</summary>
internal sealed record DeviceWorkSettingWire(string SerialNumber, string Input, string Output, int Capacity);

/// <summary>画面へ送る、ローダー。設定がない（登録だけが残った）ときは、形と置ける数が null。</summary>
internal sealed record LoaderWire(string SerialNumber, string Panel, string Kind, string? Input, string? Output, int? Capacity)
{
    public static LoaderWire From(LoaderEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var serial = entry.Registration.SerialNumber.Value;
        var panel = entry.Registration.TransferPanel.Value;
        var kind = entry.Registration.Kind.Value;
        return entry.Setting switch
        {
            LoaderConfigured { Setting: var s } => new LoaderWire(serial, panel, kind, WorkSettingsEndpoints.FormText(s.Input), WorkSettingsEndpoints.FormText(s.Output), s.Capacity),
            LoaderNotConfigured => new LoaderWire(serial, panel, kind, null, null, null),
            _ => throw new InvalidOperationException($"知らないローダーの設定の様子です（{entry.Setting}）。"),
        };
    }
}

/// <summary>画面へ送る、レシピ。工程ごとに、装置とデバイスデータの名前を並べる。</summary>
internal sealed record RecipeWire(string Id, IReadOnlyList<IReadOnlyList<RecipeDeviceWire>> Steps)
{
    public static RecipeWire From(Recipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        return new RecipeWire(recipe.Id.Value, [.. recipe.Steps.Select(s => (IReadOnlyList<RecipeDeviceWire>)[.. s.Devices.Select(d => new RecipeDeviceWire(d.Device.Value, d.Data.Value))])]);
    }

    public bool Equals(RecipeWire? other) =>
        other is not null && Id == other.Id && Steps.Count == other.Steps.Count && Steps.Zip(other.Steps).All(pair => pair.First.SequenceEqual(pair.Second));

    public override int GetHashCode() => HashCode.Combine(Id, Steps.Count);
}

/// <summary>工程に指定した装置と、デバイスデータの名前。</summary>
internal sealed record RecipeDeviceWire(string SerialNumber, string DeviceData);

/// <summary>入れるスロットの優先順位（1 が一番先）。</summary>
internal sealed record SlotRankView(int Stocker, int Slot, int Rank);
