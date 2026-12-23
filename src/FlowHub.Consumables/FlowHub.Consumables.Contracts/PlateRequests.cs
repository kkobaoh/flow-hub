using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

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
/// プレートの要る置き場所（設定があり、プレートも頼んでいる途中のプレートもない）。docs/domain/consumables.md「装置のストッカー」。
/// </summary>
/// <param name="Contents">載せる品種と個数（品種の ID の順）。</param>
/// <param name="Designated">その装置へ指名された、載せる品種の消耗品（ステーションにあるもの。ID の順）。</param>
/// <param name="Priority">置き場所の装置ごとの優先度。</param>
/// <param name="NeededBy">必要時刻（置き場所が空いた時刻と、設定した時刻の遅いほう）。</param>
public sealed record PlateNeed(
    DeviceSerialNumber Device,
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
public sealed record PlateStationCandidate(StationSerialNumber Station, long OldestArrival);

/// <summary>プレートが作れないわけ（どのステーションでもそろわない）。</summary>
/// <param name="Varieties">すべてのステーションを合わせても足りない品種と、その数（品種の ID の順）。</param>
/// <param name="StationsWithoutEmptyPlate">その消耗品の種類を扱うのに、空のプレートが足りないステーション（ID の順）。</param>
public sealed record PlateLack(IReadOnlyList<PlaceCount> Varieties, IReadOnlyList<StationSerialNumber> StationsWithoutEmptyPlate)
{
    public bool Equals(PlateLack? other) =>
        other is not null && Varieties.SequenceEqual(other.Varieties) && StationsWithoutEmptyPlate.SequenceEqual(other.StationsWithoutEmptyPlate);

    public override int GetHashCode() => HashCode.Combine(Varieties.Count, StationsWithoutEmptyPlate.Count);
}

/// <summary>ステーションに頼むプレート1枚。</summary>
/// <param name="Contents">載せる品種と個数（指名したものも数に入る）。</param>
/// <param name="Designated">載せるよう指名した消耗品。</param>
public sealed record PlateOrder(PlateRequestId Id, DeviceSerialNumber Device, int Place, PlateTypeId PlateType, IReadOnlyList<PlaceCount> Contents, IReadOnlyList<ConsumableId> Designated)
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
    DeviceSerialNumber Device,
    int Place,
    StationSerialNumber Station,
    PlateTypeId PlateType,
    IReadOnlyList<PlaceCount> Contents,
    IReadOnlyList<ConsumableId> Designated,
    DateTimeOffset RequestedAt,
    PlateRequestStage Stage,
    IReadOnlyList<ConsumableId> Made,
    bool UnansweredNoticed)
{
    /// <summary>置き場所の装置ごとの優先度（搬送の優先度に使う）。</summary>
    public DevicePriority Priority { get; init; } = DevicePriority.Unranked;

    /// <summary>必要時刻（頼んだときの置き場所の必要時刻。搬送の必要時刻に使う）。</summary>
    public DateTimeOffset NeededBy { get; init; } = RequestedAt;

    /// <summary>このプレートを届ける搬送（まだ頼んでいなければ、頼んでいない）。</summary>
    public PlateDelivery Delivery { get; init; } = PlateDelivery.NotRequested;

    public bool Equals(PlateRequestRecord? other) =>
        other is not null && Id == other.Id && Device == other.Device && Place == other.Place && Station == other.Station && PlateType == other.PlateType
        && Contents.SequenceEqual(other.Contents) && Designated.SequenceEqual(other.Designated) && RequestedAt == other.RequestedAt
        && Stage == other.Stage && Made.SequenceEqual(other.Made) && UnansweredNoticed == other.UnansweredNoticed
        && Priority == other.Priority && NeededBy == other.NeededBy && Delivery == other.Delivery;

    public override int GetHashCode() => HashCode.Combine(Id, Device, Place, Stage);
}

/// <summary>頼んだプレートを届ける搬送。</summary>
public abstract record PlateDelivery
{
    private protected PlateDelivery()
    {
    }

    /// <summary>まだ搬送を頼んでいない。</summary>
    public static PlateDelivery NotRequested { get; } = new PlateDeliveryNotRequested();

    public static PlateDelivery By(TransportId transport) => new PlateDeliveryRequested(transport);
}

/// <summary>まだ搬送を頼んでいない。</summary>
public sealed record PlateDeliveryNotRequested : PlateDelivery
{
    internal PlateDeliveryNotRequested()
    {
    }
}

/// <summary>その搬送で届ける。</summary>
public sealed record PlateDeliveryRequested : PlateDelivery
{
    internal PlateDeliveryRequested(TransportId transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        Transport = transport;
    }

    public TransportId Transport { get; }
}

/// <summary>
/// プレートの搬送の荷の参照（配車にとっては中身のわからない文字。<c>plate:番号</c>）。組み立て方と読み方を、ここに閉じ込める。
/// </summary>
public static class PlateCargo
{
    private const string Prefix = "plate:";

    /// <summary>頼んだプレートの、荷の参照。</summary>
    public static string Of(PlateRequestId request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return Prefix + request;
    }

    /// <summary>荷の参照が、頼んだプレートなら、その番号を返す。</summary>
    public static bool TryParse(string cargoRef, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out PlateRequestId? request)
    {
        ArgumentNullException.ThrowIfNull(cargoRef);
        request = cargoRef.StartsWith(Prefix, StringComparison.Ordinal)
            && long.TryParse(cargoRef.AsSpan(Prefix.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) && value >= 1
            ? new PlateRequestId(value)
            : null;
        return request is not null;
    }
}

/// <summary>
/// 積んだまま止まったプレートの、届け先にできる置き場所（載っている品種と個数が、置き場所の設定と同じで、プレートも、ほかの頼みもないところ）。
/// </summary>
/// <param name="Priority">置き場所の装置ごとの優先度。</param>
/// <param name="NeededBy">その置き場所でプレートが要るようになった時刻。</param>
public sealed record PlateDestination(DeviceSerialNumber Device, int Place, DevicePriority Priority, DateTimeOffset NeededBy);

/// <summary>装置のプレートを回収すると決めたわけ。</summary>
public enum PlateRecoveryReason
{
    /// <summary>載っている消耗品が、すべて廃棄になった（廃棄リクエストを受けた）。</summary>
    AllDiscarded,

    /// <summary>装置から、プレートごとの回収の指示があった（使い切っていなくても回収する）。</summary>
    DeviceInstruction,
}

/// <summary>
/// 回収すると決めて、まだ搬送を頼んでいない、装置の置き場所のプレート。
/// </summary>
/// <param name="Priority">置き場所の装置ごとの優先度（設定がなくなっていれば、順位なし）。</param>
/// <param name="DecidedAt">回収すると決めた時刻（搬送の必要時刻に使う）。</param>
/// <param name="Origins">載っている消耗品1つずつの、出したステーション（<paramref name="Cargo"/> と同じ並び）。</param>
/// <param name="Handling">そのプレートの消耗品の種類を扱うステーション（ID の順）。</param>
/// <param name="Cargo">載っている消耗品（ID の順）。</param>
/// <param name="PlateType">置いてあるプレートの種類。</param>
public sealed record PlateRecovery(
    DeviceSerialNumber Device,
    int Place,
    PlateTypeId PlateType,
    DevicePriority Priority,
    DateTimeOffset DecidedAt,
    PlateRecoveryReason Reason,
    IReadOnlyList<ConsumableOrigin> Origins,
    IReadOnlyList<StationSerialNumber> Handling,
    IReadOnlyList<ConsumableId> Cargo);

/// <summary>
/// 消耗品の管理が配車に渡す「運ぶものの参照」のうち、装置の置き場所から回収するプレートのもの。参照の書き方は、ここに閉じ込める。
/// </summary>
public static class PlacedPlateCargo
{
    private const string Prefix = "placed-plate:";

    /// <summary>装置の置き場所にあるプレートの、荷の参照。</summary>
    public static string Of(DeviceSerialNumber device, int place)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(place);
        return string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Prefix}{place}:{device}");
    }

    /// <summary>荷の参照が、装置の置き場所にあるプレートなら、その装置と置き場所の番号を返す。</summary>
    public static bool TryParse(string cargoRef, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DeviceSerialNumber? device, out int place)
    {
        ArgumentNullException.ThrowIfNull(cargoRef);
        device = null;
        place = 0;
        if (!cargoRef.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = cargoRef.AsSpan(Prefix.Length);
        var separator = rest.IndexOf(':');
        if (separator <= 0 || separator == rest.Length - 1
            || !int.TryParse(rest[..separator], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out place) || place < 1)
        {
            place = 0;
            return false;
        }

        device = new DeviceSerialNumber(rest[(separator + 1)..].ToString());
        return true;
    }
}
