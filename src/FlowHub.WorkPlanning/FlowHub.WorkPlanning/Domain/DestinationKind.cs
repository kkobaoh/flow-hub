using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.WorkPlanning.Domain;

/// <summary>受け渡しをする場所：受け渡しパネルと、受け渡しの相手の参照（<c>device:…</c>、<c>loader:…</c>）。</summary>
internal sealed record TransferPlace(PanelId Panel, string Endpoint);

/// <summary>
/// 運ぶ先・ワークのいる場所（<see cref="WorkAcceptor"/>）の種類ごとの扱い。
/// 受け入れる相手の種類（装置、ローダー。置き場が決まれば置き場も）を足すときは、このファイルだけを直す（<see cref="Of"/> と <see cref="At"/> に1つずつ足し、種類の型を1つ足す）。
/// </summary>
internal abstract record DestinationKind
{
    private DestinationKind()
    {
    }

    /// <summary>受け入れる相手の種類。</summary>
    /// <exception cref="ArgumentOutOfRangeException">知らない種類の相手のとき。</exception>
    public static DestinationKind Of(WorkAcceptor acceptor) => acceptor switch
    {
        DeviceAcceptor { SerialNumber: var device } => new DeviceDestination(device),
        LoaderAcceptor { SerialNumber: var loader } => new LoaderDestination(loader),
        _ => throw new ArgumentOutOfRangeException(nameof(acceptor), acceptor, "知らない、受け入れる相手です。"),
    };

    /// <summary>ワークのいる場所の相手（運ぶ先の候補があるのは、ローダーか装置の上のワークだけ）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">ローダーの上でも装置の上でもないとき（AGV の中、所在不明）。</exception>
    public static WorkAcceptor At(WorkLocation location) => location switch
    {
        OnLoader { Loader: var loader } => WorkAcceptor.Loader(loader),
        OnDevice { Device: var device } => WorkAcceptor.Device(device),
        _ => throw new ArgumentOutOfRangeException(nameof(location), location, "知らないワークの所在です。"),
    };

    /// <summary>シリアルナンバー（同じ条件のときの並べ順）。</summary>
    public abstract string SerialNumber { get; }

    /// <summary>登録にある、受け渡しをする場所（登録になければ null）。</summary>
    public abstract TransferPlace? PlaceIn(IEquipmentDirectory equipment);

    private sealed record DeviceDestination(DeviceSerialNumber Device) : DestinationKind
    {
        public override string SerialNumber => Device.Value;

        public override TransferPlace? PlaceIn(IEquipmentDirectory equipment) =>
            equipment.Find(Device) is RegisteredDevice { Registration.TransferPanel: var panel } ? new TransferPlace(panel, TransferPartnerReference.Of(Device)) : null;
    }

    private sealed record LoaderDestination(LoaderSerialNumber Loader) : DestinationKind
    {
        public override string SerialNumber => Loader.Value;

        public override TransferPlace? PlaceIn(IEquipmentDirectory equipment) =>
            equipment.Find(Loader) is RegisteredLoader { Registration.TransferPanel: var panel } ? new TransferPlace(panel, TransferPartnerReference.Of(Loader)) : null;
    }
}
