using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 消耗品の構成（加工の種類、品種、入庫の予定）を加える・変える・消した結果。
/// </summary>
public enum ConfigurationChangeResult
{
    /// <summary>保存した（消したときも、これを返す）。</summary>
    Saved,

    /// <summary>同じ名前（ID）のものが、すでにある。入庫の予定では、ほかの品種に対応させてあるか、消耗品の記録にある ID。</summary>
    AlreadyRegistered,

    /// <summary>変える・消す相手か、指した加工の種類や品種がない。</summary>
    NotFound,

    /// <summary>
    /// 使われているので、変えられない・消せない（品種のある加工の種類、消耗品の記録かストッカーの設定（1個以上）にある品種、
    /// 消耗品・予約・指名・受け渡しの途中がある装置とステーション）。
    /// </summary>
    InUse,

    /// <summary>受け渡しパネルが、公開中のマップの受け渡しパネルでないか、ほかの装置かステーションが使っている。</summary>
    PanelUnavailable,

    /// <summary>減らすストッカーかスロットが空でない（消耗品がある、届ける入れ先に決めた、加工中の消耗品の元のスロット）。</summary>
    SlotsOccupied,

    /// <summary>減らすプレートの置き場所に、プレートがあるか、頼んでいるプレートがある。</summary>
    PlacesOccupied,

    /// <summary>減らしたあとのスロットの数より、ストッカーの設定の個数の合計が多い。</summary>
    ExceedsStockerSetting,

    /// <summary>
    /// 装置の種類を入れていないので、加えられない（シリアルナンバーの形が違って、先頭の2文字を既定の値にできない）。
    /// </summary>
    KindRequired,

    /// <summary>装置の種類を変えると、レシピで同じ工程に並んだ装置と種類がずれるので、変えられない。</summary>
    KindConflict,

    /// <summary>その装置かステーションとの搬送がまだ終わっていない（許可を待っている受け渡しがある）ので、受け渡しパネルを変えられない。</summary>
    TransferInProgress,
}

/// <summary>
/// 画面に出す、消耗品の構成（加工の種類、品種、装置、ステーション）。
/// </summary>
/// <param name="ProcessTypes">加工の種類（ID の順）。</param>
/// <param name="Varieties">品種（ID の順）。</param>
/// <param name="Devices">装置（ID の順）。</param>
/// <param name="Stations">ステーション（ID の順）。</param>
public sealed record ConsumablesConfigurationView(
    IReadOnlyList<ProcessTypeId> ProcessTypes,
    IReadOnlyList<VarietyConfigurationView> Varieties,
    IReadOnlyList<DeviceConfigurationView> Devices,
    IReadOnlyList<StationConfigurationView> Stations)
{
    /// <summary>消耗品の種類（コードで決めた順）と、その設定。</summary>
    public IReadOnlyList<ConsumableKindView> Kinds { get; init; } = [];

    /// <summary>プレートの種類（ID の順）。</summary>
    public IReadOnlyList<PlateTypeView> PlateTypes { get; init; } = [];

    /// <summary>ステーションの選び方。</summary>
    public StationSelectionRule StationSelection { get; init; } = StationSelectionRule.Nearest;

    /// <summary>プレートを運ぶキャリアの種類。</summary>
    public PlateCarrier PlateCarrier { get; init; } = PlateCarrier.NotSet;

    public bool Equals(ConsumablesConfigurationView? other) =>
        other is not null
        && ProcessTypes.SequenceEqual(other.ProcessTypes)
        && Kinds.SequenceEqual(other.Kinds)
        && PlateTypes.SequenceEqual(other.PlateTypes)
        && StationSelection == other.StationSelection
        && PlateCarrier == other.PlateCarrier
        && Varieties.SequenceEqual(other.Varieties)
        && Devices.SequenceEqual(other.Devices)
        && Stations.SequenceEqual(other.Stations);

    public override int GetHashCode() => HashCode.Combine(ProcessTypes.Count, Varieties.Count);
}

/// <summary>画面に出す、消耗品の種類と、その設定。</summary>
/// <param name="HasVarieties">その消耗品の種類の品種があるか（あれば、加工の種類を変えられない）。</param>
public sealed record ConsumableKindView(ConsumableKind Kind, KindSetup Setup, bool HasVarieties);

/// <summary>画面に出す、プレートの種類。</summary>
/// <param name="UsedBy">使っている消耗品の種類（コードで決めた順。あれば消せない）。</param>
public sealed record PlateTypeView(PlateTypeSettings Settings, IReadOnlyList<ConsumableKind> UsedBy)
{
    /// <summary>ステーションごとの空のプレートの枚数（知らせのあったステーションだけ。ID の順）。</summary>
    public IReadOnlyList<EmptyPlateCount> EmptyPlates { get; init; } = [];

    public bool Equals(PlateTypeView? other) =>
        other is not null && Settings == other.Settings && UsedBy.SequenceEqual(other.UsedBy) && EmptyPlates.SequenceEqual(other.EmptyPlates);

    public override int GetHashCode() => Settings.GetHashCode();
}

/// <summary>
/// 画面に出す、品種の構成。
/// </summary>
/// <param name="ExpectedIds">入庫の予定（前もって対応させた ID。ID の順）。外せる。</param>
/// <param name="StockedIds">消耗品の記録にある、この品種の ID（ID の順）。外せない。</param>
/// <param name="InUse">使われているか（消耗品の記録か、ストッカーの設定（1個以上）にある）。使われていたら、消耗品の種類を変えられず、消せない。</param>
public sealed record VarietyConfigurationView(
    VarietyId Variety,
    ConsumableKind Kind,
    IReadOnlyList<ConsumableId> ExpectedIds,
    IReadOnlyList<ConsumableId> StockedIds,
    bool InUse)
{
    public bool Equals(VarietyConfigurationView? other) =>
        other is not null
        && Variety == other.Variety
        && Kind == other.Kind
        && ExpectedIds.SequenceEqual(other.ExpectedIds)
        && StockedIds.SequenceEqual(other.StockedIds)
        && InUse == other.InUse;

    public override int GetHashCode() => HashCode.Combine(Variety, Kind, InUse);
}

/// <summary>
/// 画面に出す、装置の構成。
/// </summary>
/// <param name="SlotsPerStocker">ストッカーごとのスロットの数。</param>
/// <param name="OccupiedSlots">ふさがっているスロット（減らせない。番号の順）。</param>
/// <param name="InUse">使われているか（消耗品・届ける予約・指名・受け渡しの途中がある）。使われていたら、受け渡しパネルを変えられず、消せない。</param>
public sealed record DeviceConfigurationView(
    DeviceSerialNumber Device,
    Map.Contracts.PanelId TransferPanel,
    IReadOnlyList<int> SlotsPerStocker,
    IReadOnlyList<SlotRef> OccupiedSlots,
    bool InUse)
{
    /// <summary>入れるスロットの優先順位（順位を設定したスロットだけ）。</summary>
    public IReadOnlyDictionary<SlotRef, int> SlotRanks { get; init; } = new Dictionary<SlotRef, int>();

    /// <summary>プレートの置き場所の枚数。</summary>
    public int PlatePlaces { get; init; }

    /// <summary>装置の登録（Equipment）にある中身（装置の種類など）。装置の登録につないでいなければ、登録していないものとして出す。</summary>
    public DeviceLookup Registration { get; init; } = DeviceLookup.Unknown;

    public bool Equals(DeviceConfigurationView? other) =>
        other is not null
        && Device == other.Device
        && PlatePlaces == other.PlatePlaces
        && TransferPanel == other.TransferPanel
        && Registration == other.Registration
        && SlotsPerStocker.SequenceEqual(other.SlotsPerStocker)
        && OccupiedSlots.SequenceEqual(other.OccupiedSlots)
        && InUse == other.InUse
        && SlotRanks.Count == other.SlotRanks.Count && SlotRanks.All(pair => other.SlotRanks.TryGetValue(pair.Key, out var rank) && rank == pair.Value);

    public override int GetHashCode() => HashCode.Combine(Device, TransferPanel, InUse);
}

/// <summary>画面に出す、ステーションの構成。</summary>
/// <param name="InUse">使われているか（消耗品・届ける予約・回収の予約・受け渡しの途中がある）。使われていたら、受け渡しパネルを変えられず、消せない。</param>
public sealed record StationConfigurationView(StationSerialNumber Station, Map.Contracts.PanelId TransferPanel, bool InUse)
{
    /// <summary>扱える消耗品の種類（コードで決めた順）。</summary>
    public IReadOnlyList<ConsumableKind> Kinds { get; init; } = [];

    public bool Equals(StationConfigurationView? other) =>
        other is not null && Station == other.Station && TransferPanel == other.TransferPanel && InUse == other.InUse && Kinds.SequenceEqual(other.Kinds);

    public override int GetHashCode() => HashCode.Combine(Station, TransferPanel, InUse);
}
