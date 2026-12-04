namespace FlowHub.Consumables.Contracts;

/// <summary>ステーションに頼んだプレートの番号（システムが付ける。1 から）。</summary>
public sealed record PlateRequestId
{
    public PlateRequestId(long value)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
        Value = value;
    }

    public long Value { get; }

    public override string ToString() => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
}

/// <summary>
/// プレートの要る置き場所（設定があり、プレートも頼んでいる途中のプレートもない）。docs/domain.md「装置のストッカー」。
/// </summary>
/// <param name="Contents">載せる品種と個数（品種の ID の順）。</param>
/// <param name="Designated">その装置へ指名された、載せる品種の消耗品（ステーションにあるもの。ID の順）。</param>
/// <param name="Priority">置き場所の装置ごとの優先度。</param>
/// <param name="NeededBy">必要時刻（置き場所が空いた時刻と、設定した時刻の遅いほう）。</param>
public sealed record PlateNeed(
    DeviceId Device,
    int Place,
    ConsumableKind Kind,
    PlateTypeId PlateType,
    IReadOnlyList<PlaceCount> Contents,
    IReadOnlyList<ConsumableId> Designated,
    DevicePriority Priority,
    DateTimeOffset NeededBy)
{
    public bool Equals(PlateNeed? other) =>
        other is not null && Device == other.Device && Place == other.Place && Kind == other.Kind && PlateType == other.PlateType
        && Contents.SequenceEqual(other.Contents) && Designated.SequenceEqual(other.Designated) && Priority == other.Priority && NeededBy == other.NeededBy;

    public override int GetHashCode() => HashCode.Combine(Device, Place, PlateType, NeededBy);
}

/// <summary>プレートを作れるステーション（載せるものと空のプレートがそろう）。</summary>
/// <param name="OldestArrival">載せる品種のうち、一番古いものの入庫した順（小さいほど古い）。</param>
public sealed record PlateStationCandidate(StationId Station, long OldestArrival);

/// <summary>プレートが作れないわけ（どのステーションでもそろわない）。</summary>
/// <param name="Varieties">すべてのステーションを合わせても足りない品種と、その数（品種の ID の順）。</param>
/// <param name="StationsWithoutEmptyPlate">その消耗品の種類を扱うのに、空のプレートが足りないステーション（ID の順）。</param>
public sealed record PlateLack(IReadOnlyList<PlaceCount> Varieties, IReadOnlyList<StationId> StationsWithoutEmptyPlate)
{
    public bool Equals(PlateLack? other) =>
        other is not null && Varieties.SequenceEqual(other.Varieties) && StationsWithoutEmptyPlate.SequenceEqual(other.StationsWithoutEmptyPlate);

    public override int GetHashCode() => HashCode.Combine(Varieties.Count, StationsWithoutEmptyPlate.Count);
}

/// <summary>ステーションに頼むプレート1枚。</summary>
/// <param name="Contents">載せる品種と個数（指名したものも数に入る）。</param>
/// <param name="Designated">載せるよう指名した消耗品。</param>
public sealed record PlateOrder(PlateRequestId Id, DeviceId Device, int Place, PlateTypeId PlateType, IReadOnlyList<PlaceCount> Contents, IReadOnlyList<ConsumableId> Designated)
{
    public bool Equals(PlateOrder? other) =>
        other is not null && Id == other.Id && Device == other.Device && Place == other.Place && PlateType == other.PlateType
        && Contents.SequenceEqual(other.Contents) && Designated.SequenceEqual(other.Designated);

    public override int GetHashCode() => HashCode.Combine(Id, Device, Place);
}

/// <summary>プレートを頼まれたステーションの応答。</summary>
public enum PlateAnswer
{
    /// <summary>作れる（AGV を向かわせる）。</summary>
    CanMake,

    /// <summary>作れない（足りないものとして、1回知らせて待つ）。</summary>
    CannotMake,
}

/// <summary>頼んだプレートの段階。</summary>
public enum PlateRequestStage
{
    /// <summary>頼んで、応答を待っている。</summary>
    Requested,

    /// <summary>作れると応答があった。</summary>
    Accepted,

    /// <summary>できた（載せた消耗品の ID の知らせがあった）。</summary>
    Made,
}

/// <summary>DB に残す、頼んだプレート（再起動したら戻す）。</summary>
/// <param name="Made">できたときに載せた消耗品（できていなければ空）。</param>
/// <param name="UnansweredNoticed">応答がないことを、もう画面で知らせたか。</param>
public sealed record PlateRequestRecord(
    PlateRequestId Id,
    DeviceId Device,
    int Place,
    StationId Station,
    PlateTypeId PlateType,
    IReadOnlyList<PlaceCount> Contents,
    IReadOnlyList<ConsumableId> Designated,
    DateTimeOffset RequestedAt,
    PlateRequestStage Stage,
    IReadOnlyList<ConsumableId> Made,
    bool UnansweredNoticed)
{
    public bool Equals(PlateRequestRecord? other) =>
        other is not null && Id == other.Id && Device == other.Device && Place == other.Place && Station == other.Station && PlateType == other.PlateType
        && Contents.SequenceEqual(other.Contents) && Designated.SequenceEqual(other.Designated) && RequestedAt == other.RequestedAt
        && Stage == other.Stage && Made.SequenceEqual(other.Made) && UnansweredNoticed == other.UnansweredNoticed;

    public override int GetHashCode() => HashCode.Combine(Id, Device, Place, Stage);
}
