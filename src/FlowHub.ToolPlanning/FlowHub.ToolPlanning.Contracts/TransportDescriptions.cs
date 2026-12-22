using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Contracts;

/// <summary>消耗品の搬送の目的。</summary>
public enum TransportPurpose
{
    /// <summary>ステーションから装置へ届ける。</summary>
    Delivery,

    /// <summary>装置からステーションへ回収する。</summary>
    Recovery,

    /// <summary>取りやめて積んだまま止まっている AGV から、装置へ届ける。</summary>
    DeliveryFromAgv,

    /// <summary>取りやめて積んだまま止まっている AGV から、ステーションへ返す。</summary>
    ReturnFromAgv,
}

/// <summary>消耗品の搬送の方式（docs/domain/dispatching.md「搬送の考え方」）。画面の搬送の一覧に札で出す。</summary>
public enum TransportMethod
{
    /// <summary>カンバン方式（使われたこと、カンバンの枚数＝ストッカーの設定が変わったことで、システムが指令する）。</summary>
    Kanban,

    /// <summary>1回きりのカンバン（指名、取りやめの後始末。1回運んだら消える）。</summary>
    OneTimeKanban,

    /// <summary>異常の復旧（ID の照合エラーの不整合の回収など）。</summary>
    AbnormalRecovery,
}

/// <summary>運ぶものの、品種ごとの数。</summary>
/// <param name="Variety">品種（未登録の ID など、わからないこともある）。</param>
public sealed record CargoCount(ConsumableVariety Variety, int Count);

/// <summary>
/// 頼んだ消耗品の搬送の中身（画面の搬送の一覧に出すため。配車は運ぶものを知らないので、頼んだ側が出す）。
/// </summary>
/// <param name="Method">搬送の方式（カンバン、1回きりのカンバン、異常の復旧）。</param>
/// <param name="Cargo">品種ごとの数（品種の ID の順。わからないものは最後）。</param>
/// <param name="CargoIds">運ぶ消耗品の ID（頼んだ順）。消耗品から、それが入っている搬送を引くために使う。</param>
public sealed record TransportDescription(TransportPurpose Purpose, TransportMethod Method, IReadOnlyList<CargoCount> Cargo, IReadOnlyList<ConsumableId> CargoIds)
{
    /// <summary>プレートごと運ぶなら、そのプレート（種類と、届ける先か回収する元の置き場所）。</summary>
    public TransportPlate Plate { get; init; } = TransportPlate.None;

    public bool Equals(TransportDescription? other) =>
        other is not null && Purpose == other.Purpose && Method == other.Method && Cargo.SequenceEqual(other.Cargo) && CargoIds.SequenceEqual(other.CargoIds) && Plate == other.Plate;

    public override int GetHashCode() => HashCode.Combine(Purpose, Cargo.Count);
}

/// <summary>搬送でプレートごと運ぶか。</summary>
public abstract record TransportPlate
{
    private protected TransportPlate()
    {
    }

    /// <summary>プレートでは運ばない。</summary>
    public static TransportPlate None { get; } = new NoTransportPlate();
}

/// <summary>プレートでは運ばない。</summary>
public sealed record NoTransportPlate : TransportPlate
{
    internal NoTransportPlate()
    {
    }
}

/// <summary>プレートごと運ぶ（届けるなら届ける先、回収するなら回収する元の置き場所）。</summary>
public sealed record PlateAtPlace(PlateTypeId PlateType, DeviceSerialNumber Device, int Place) : TransportPlate;

