namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 消耗品の個体の ID。
/// </summary>
public sealed record ConsumableId
{
    public ConsumableId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>
/// 消耗品の状態（新品か中古品か）。加工部に取り込まれた時点で中古品になる。
/// </summary>
public enum ConsumableCondition
{
    New,
    Used,
}

/// <summary>
/// 装置の ID。
/// </summary>
public sealed record DeviceId
{
    public DeviceId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>
/// ステーションの ID。
/// </summary>
public sealed record StationId
{
    public StationId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>
/// 加工の種類の ID。
/// </summary>
public sealed record ProcessTypeId
{
    public ProcessTypeId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>
/// 品種の ID。互換性は品種の中だけで、品種の間に互換性はない。
/// </summary>
public sealed record VarietyId
{
    public VarietyId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>消耗品の品種（未登録の ID を仮に登録したものなど、わからないこともある）。</summary>
public abstract record ConsumableVariety
{
    /// <summary>わからない。</summary>
    public static ConsumableVariety Unknown { get; } = new UnknownVariety();

    public static ConsumableVariety Of(VarietyId variety) => new KnownVariety(variety);
}

/// <summary>品種がわからない。</summary>
public sealed record UnknownVariety : ConsumableVariety;

/// <summary>品種。</summary>
public sealed record KnownVariety(VarietyId Variety) : ConsumableVariety;

/// <summary>消耗品の加工の種類（わからないこともある）。</summary>
public abstract record ConsumableProcessType
{
    /// <summary>わからない。</summary>
    public static ConsumableProcessType Unknown { get; } = new UnknownProcessType();

    public static ConsumableProcessType Of(ProcessTypeId processType) => new KnownProcessType(processType);
}

/// <summary>加工の種類がわからない。</summary>
public sealed record UnknownProcessType : ConsumableProcessType;

/// <summary>加工の種類。</summary>
public sealed record KnownProcessType(ProcessTypeId ProcessType) : ConsumableProcessType;

/// <summary>届け先の装置が決まっているか（指名、届ける予約）。</summary>
public abstract record DeviceTarget
{
    /// <summary>決まっていない。</summary>
    public static DeviceTarget None { get; } = new NoDeviceTarget();

    public static DeviceTarget To(DeviceId device) => new DeviceTargeted(device);
}

/// <summary>届け先の装置は決まっていない。</summary>
public sealed record NoDeviceTarget : DeviceTarget;

/// <summary>届け先の装置。</summary>
public sealed record DeviceTargeted(DeviceId Device) : DeviceTarget;
