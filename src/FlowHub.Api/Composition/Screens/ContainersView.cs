using FlowHub.Consumables.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// 画面へ送る、消耗品の入れ物（プレート）の一覧（消耗品のスタンダード。「消耗品の検索と手入力」の画面の入れ物の一覧）。変わるたびに番号を進める。
/// インテグレーテッドでは、いつも空。
/// </summary>
/// <param name="Version">様子の番号。1から始まり、変わるたびに1つ進む。</param>
/// <param name="Containers">入れ物（ID の順）。</param>
internal sealed record ContainersSnapshot(long Version, IReadOnlyList<ContainerSnapshot> Containers)
{
    public bool Equals(ContainersSnapshot? other) => other is not null && Version == other.Version && Containers.SequenceEqual(other.Containers);

    public override int GetHashCode() => HashCode.Combine(Version, Containers.Count);
}

/// <summary>画面へ送る、1つの入れ物。</summary>
/// <param name="Kind">入れ物の種類（プレートの種類）。</param>
internal sealed record ContainerSnapshot(string Id, string Kind, ContainerPlaceView Place)
{
    public static ContainerSnapshot From(ContainerRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new(record.Id.Value, record.Kind.Value, ContainerPlaceView.From(record.Location));
    }
}

/// <summary>画面へ送る、入れ物の所在。</summary>
/// <param name="Kind"><c>station</c>、<c>device</c>、<c>agv</c>（AGV の中）、<c>lost</c>（所在不明）。</param>
/// <param name="SerialNumber">ステーションか装置のシリアルナンバー（ほかは null）。</param>
/// <param name="TransportId">積んだ搬送の番号（AGV の中のときだけ）。</param>
/// <param name="LostReason">所在不明にしたわけ（<c>idMismatch</c>、<c>transferInterrupted</c>、<c>restarted</c>。所在不明のときだけ）。</param>
internal sealed record ContainerPlaceView(string Kind, string? SerialNumber, long? TransportId, string? LostReason)
{
    public static ContainerPlaceView From(ContainerLocation location) => location switch
    {
        ContainerAt { Place: StationContainerPlace station } => new("station", station.SerialNumber.Value, null, null),
        ContainerAt { Place: DeviceContainerPlace device } => new("device", device.SerialNumber.Value, null, null),
        ContainerInAgv { LoadedBy: var transport } => new("agv", null, transport.Value, null),
        ContainerLost { Reason: var reason } => new("lost", null, null, LostReasonText(reason)),
        _ => throw new ArgumentOutOfRangeException(nameof(location), location, "知らない、入れ物の所在です。"),
    };

    private static string LostReasonText(ContainerLostReason reason) => reason switch
    {
        ContainerLostReason.IdMismatch => "idMismatch",
        ContainerLostReason.TransferInterrupted => "transferInterrupted",
        ContainerLostReason.Restarted => "restarted",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、所在不明にしたわけです。"),
    };
}

/// <summary>画面へ送る、搬送で運んでいる入れ物（消耗品のスタンダード。目的は <c>container</c>）。</summary>
/// <param name="Kind">入れ物の種類（プレートの種類）。搬送の途中で記録から外した入れ物は、わからないので null。</param>
internal sealed record TransportContainerView(string Id, string? Kind)
{
    /// <summary>
    /// 入れ物の搬送の運ぶものの参照（<c>container:ID</c>）から作る。記録にあれば種類を添える。入れ物の参照でなければ null。
    /// </summary>
    public static TransportContainerView? OfCargo(string cargo, IReadOnlyDictionary<ContainerId, ContainerRecord> containers)
    {
        ArgumentNullException.ThrowIfNull(cargo);
        ArgumentNullException.ThrowIfNull(containers);
        return ContainerId.TryParseCargoRef(cargo, out var id) ? new TransportContainerView(id.Value, containers.GetValueOrDefault(id)?.Kind.Value) : null;
    }
}
