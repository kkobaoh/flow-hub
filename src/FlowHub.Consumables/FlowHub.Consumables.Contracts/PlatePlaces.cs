using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// プレートの置き場所1つの、ストッカーの設定（載せる品種と個数、装置ごとの優先度）。
/// 置き場所は消耗品の種類を持たず、設定した品種から決まる（docs/domain/consumables.md「装置のストッカー」）。
/// </summary>
public sealed record PlatePlaceSetting
{
    /// <param name="Counts">品種ごとに載せる個数（0 以上）。</param>
    public PlatePlaceSetting(IReadOnlyDictionary<VarietyId, int> Counts)
    {
        ArgumentNullException.ThrowIfNull(Counts);
        foreach (var count in Counts.Values)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(count, nameof(Counts));
        }

        this.Counts = new Dictionary<VarietyId, int>(Counts);
    }

    /// <summary>品種ごとに載せる個数。</summary>
    public IReadOnlyDictionary<VarietyId, int> Counts { get; }

    /// <summary>その置き場所の装置ごとの優先度（空なら順位なし）。</summary>
    public DevicePriority Priority { get; init; } = DevicePriority.Unranked;

    /// <summary>載せる個数の合計。</summary>
    public int Total => Counts.Values.Sum();

    /// <summary>品種の行を除いた設定。</summary>
    public PlatePlaceSetting Without(VarietyId variety) =>
        new(Counts.Where(c => c.Key != variety).ToDictionary(c => c.Key, c => c.Value)) { Priority = Priority };

    public bool Equals(PlatePlaceSetting? other) =>
        other is not null
        && Priority == other.Priority
        && Counts.Count == other.Counts.Count
        && Counts.All(pair => other.Counts.TryGetValue(pair.Key, out var count) && count == pair.Value);

    public override int GetHashCode() => HashCode.Combine(Priority, Counts.Count);
}

/// <summary>置き場所の設定の1行（品種と個数）。</summary>
public sealed record PlaceCount(VarietyId Variety, int Count);

/// <summary>画面に出す、プレートの置き場所1つの設定。</summary>
/// <param name="Place">置き場所の番号（1 から）。</param>
/// <param name="Counts">載せる品種と個数（品種の ID の順。設定していなければ空）。</param>
public sealed record PlatePlaceLine(int Place, IReadOnlyList<PlaceCount> Counts)
{
    /// <summary>装置ごとの優先度（空なら順位なし）。</summary>
    public DevicePriority Priority { get; init; } = DevicePriority.Unranked;

    /// <summary>置き場所のプレート（ない、頼んでいる、置いてある）。</summary>
    public PlacePlate Plate { get; init; } = PlacePlate.None;

    /// <summary>「確かめてください」か（プレートが所在不明になった。人が確かめて解くまで、プレートを頼まない）。</summary>
    public bool NeedsCheck { get; init; }

    public bool Equals(PlatePlaceLine? other) =>
        other is not null && Place == other.Place && Priority == other.Priority && Counts.SequenceEqual(other.Counts) && Plate == other.Plate && NeedsCheck == other.NeedsCheck;

    public override int GetHashCode() => HashCode.Combine(Place, Priority, Counts.Count);
}

/// <summary>プレートを運ぶ兼用 AGV のキャリアの種類（どのプレートの種類でも1つ。画面で決める）。</summary>
public abstract record PlateCarrier
{
    private protected PlateCarrier()
    {
    }

    /// <summary>まだ決めていない（プレートの搬送を頼めない）。</summary>
    public static PlateCarrier NotSet { get; } = new PlateCarrierNotSet();

    public static PlateCarrier Of(CarrierTypeId carrier) => new PlateCarrierSet(carrier);
}

/// <summary>まだ決めていない。</summary>
public sealed record PlateCarrierNotSet : PlateCarrier
{
    internal PlateCarrierNotSet()
    {
    }
}

/// <summary>決めてある。</summary>
public sealed record PlateCarrierSet : PlateCarrier
{
    internal PlateCarrierSet(CarrierTypeId carrier)
    {
        ArgumentNullException.ThrowIfNull(carrier);
        Carrier = carrier;
    }

    public CarrierTypeId Carrier { get; }
}

/// <summary>ステーションにある、あるプレートの種類の空のプレートの枚数。</summary>
public sealed record EmptyPlateCount(StationSerialNumber Station, int Count);

/// <summary>置き場所のプレートの様子。</summary>
public abstract record PlacePlate
{
    private protected PlacePlate()
    {
    }

    /// <summary>プレートがなく、頼んでもいない。</summary>
    public static PlacePlate None { get; } = new NoPlacePlate();
}

/// <summary>プレートがなく、頼んでもいない。</summary>
public sealed record NoPlacePlate : PlacePlate
{
    internal NoPlacePlate()
    {
    }
}

/// <summary>ステーションにプレートを頼んでいる（届けている途中も）。</summary>
public sealed record RequestedPlacePlate(PlateRequestId Request, StationSerialNumber Station, PlateRequestStage Stage) : PlacePlate;

/// <summary>プレートが置いてあり、載っている消耗品（ID の順）。</summary>
public sealed record PlacedPlacePlate(PlateTypeId PlateType, IReadOnlyList<HeldConsumable> Consumables) : PlacePlate
{
    /// <summary>回収の様子（回収しない、回収すると決めた、回収を頼んだ）。</summary>
    public PlateRecoveryStatus Recovery { get; init; } = PlateRecoveryStatus.None;

    public bool Equals(PlacedPlacePlate? other) =>
        other is not null && PlateType == other.PlateType && Consumables.SequenceEqual(other.Consumables) && Recovery == other.Recovery;

    public override int GetHashCode() => HashCode.Combine(PlateType, Consumables.Count);
}

/// <summary>置き場所のプレートの回収の様子。</summary>
public abstract record PlateRecoveryStatus
{
    private protected PlateRecoveryStatus()
    {
    }

    /// <summary>回収しない。</summary>
    public static PlateRecoveryStatus None { get; } = new NoPlateRecovery();
}

/// <summary>回収しない。</summary>
public sealed record NoPlateRecovery : PlateRecoveryStatus
{
    internal NoPlateRecovery()
    {
    }
}

/// <summary>回収すると決めて、まだ搬送を頼んでいない。</summary>
/// <param name="WaitingForProcessing">加工部に取り込んでいるものが戻るのを待っている。</param>
public sealed record PlateRecoveryDecided(PlateRecoveryReason Reason, bool WaitingForProcessing) : PlateRecoveryStatus;

/// <summary>回収の搬送を頼んだ。</summary>
public sealed record PlateRecoveryRequested(PlateRecoveryReason Reason, TransportId Transport) : PlateRecoveryStatus;

/// <summary>ステーションにある、あるプレートの種類の空のプレートの枚数。</summary>
public sealed record PlateTypeCount(PlateTypeId PlateType, int Count);

/// <summary>ステーションに頼んでいるプレート（画面に出す）。</summary>
/// <param name="Unanswered">応答もできた知らせもないまま、決まった時間がたったか。</param>
public sealed record StationPlateRequest(
    PlateRequestId Request,
    DeviceSerialNumber Device,
    int Place,
    IReadOnlyList<PlaceCount> Contents,
    PlateRequestStage Stage,
    DateTimeOffset RequestedAt,
    bool Unanswered)
{
    public bool Equals(StationPlateRequest? other) =>
        other is not null && Request == other.Request && Device == other.Device && Place == other.Place && Contents.SequenceEqual(other.Contents)
        && Stage == other.Stage && RequestedAt == other.RequestedAt && Unanswered == other.Unanswered;

    public override int GetHashCode() => HashCode.Combine(Request, Stage, Unanswered);
}
