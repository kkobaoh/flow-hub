using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 装置のストッカーとの受け渡しの許可の中身：出し入れする消耗品と、スロット（降ろすときは入れ先、回収するときは取り出し元）。
/// </summary>
public sealed record StockerTransferContents(IReadOnlyList<CargoSlot> Cargo) : TransferContents
{
    public bool Equals(StockerTransferContents? other) => other is not null && Cargo.SequenceEqual(other.Cargo);

    public override int GetHashCode() => Cargo.Count;
}

/// <summary>ステーションとの受け渡しの許可の中身：出し入れする消耗品。</summary>
public sealed record StationTransferContents(IReadOnlyList<ConsumableId> Cargo) : TransferContents
{
    public bool Equals(StationTransferContents? other) => other is not null && Cargo.SequenceEqual(other.Cargo);

    public override int GetHashCode() => Cargo.Count;
}

/// <summary>
/// 装置とのプレートの受け渡しの許可の中身：置き場所の番号と、プレートに載っている消耗品（降ろすとき）。回収するときは、取り出す置き場所の番号と、載っている消耗品。
/// </summary>
public sealed record DevicePlateTransferContents(int Place, IReadOnlyList<ConsumableId> Cargo) : TransferContents
{
    public bool Equals(DevicePlateTransferContents? other) => other is not null && Place == other.Place && Cargo.SequenceEqual(other.Cargo);

    public override int GetHashCode() => HashCode.Combine(Place, Cargo.Count);
}

/// <summary>
/// ステーションとの、頼んだプレートの受け渡しの許可の中身。積むときは、できる前でも出し、ステーションができてから積んで、載せた消耗品を付けて完了を知らせてくる。
/// </summary>
public sealed record StationPlateTransferContents(PlateRequestId Request) : TransferContents;

/// <summary>消耗品の受け渡しの完了で、相手が知らせてくる中身：出し入れした消耗品の ID。</summary>
public sealed record ConsumablesTransferred(IReadOnlyList<ConsumableId> Ids) : TransferredItems
{
    public bool Equals(ConsumablesTransferred? other) => other is not null && Ids.SequenceEqual(other.Ids);

    public override int GetHashCode() => Ids.Count;
}
