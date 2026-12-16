using System.Diagnostics.CodeAnalysis;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Contracts;

// 消耗品のスタンダード（docs/domain/host-link.md「消耗品のスタンダード」）の、入れ物（プレート）の記録。
// 入れ物を、ワークと同じように1つずつの ID で運ぶ。載っている消耗品の ID は知らない（入れ物の ID と所在だけを持つ）。
// インテグレーテッド（今の自動供給）では使わない。

/// <summary>
/// 入れ物（プレート）の ID（上位が付ける）。前後の空白は落とす。
/// </summary>
public sealed record ContainerId
{
    /// <summary>ID の長さの上限（DB に残すため）。</summary>
    public const int MaxLength = 100;

    private const string CargoPrefix = "container:";

    /// <exception cref="ArgumentException">空か、空白だけのとき。<see cref="MaxLength"/> より長いとき。</exception>
    public ContainerId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var trimmed = value.Trim();
        if (trimmed.Length > MaxLength)
        {
            throw new ArgumentException($"入れ物の ID は {MaxLength} 文字までです。", nameof(value));
        }

        Value = trimmed;
    }

    public string Value { get; }

    /// <summary>配車に渡す、運ぶものの参照（<c>container:ID</c>）。書き方は、ここにだけ置く。</summary>
    public string CargoRef => CargoPrefix + Value;

    /// <summary>配車に渡した、運ぶものの参照を読む。入れ物の参照でなければ false。</summary>
    public static bool TryParseCargoRef(string cargoRef, [NotNullWhen(true)] out ContainerId? container)
    {
        ArgumentNullException.ThrowIfNull(cargoRef);
        container = cargoRef.StartsWith(CargoPrefix, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(cargoRef[CargoPrefix.Length..])
            && cargoRef.Length - CargoPrefix.Length <= MaxLength
            ? new ContainerId(cargoRef[CargoPrefix.Length..])
            : null;
        return container is not null;
    }

    public override string ToString() => Value;
}

/// <summary>入れ物を受け渡す場所（ステーションか装置）。</summary>
public abstract record ContainerPlace
{
    private protected ContainerPlace()
    {
    }

    public static ContainerPlace Station(StationSerialNumber station) => new StationContainerPlace(station);

    public static ContainerPlace Device(DeviceSerialNumber device) => new DeviceContainerPlace(device);

    /// <summary>配車に渡す、受け渡しの相手の参照（<see cref="TransferPartnerReference"/>）。</summary>
    public abstract string Endpoint { get; }

    /// <summary>受け渡しの窓口に渡す、受け渡しの相手。</summary>
    public abstract TransferPartner Partner { get; }

    /// <summary>画面とログに出す名前（シリアルナンバー）。</summary>
    public abstract string Name { get; }

    /// <summary>受け渡しの相手の参照から読む。ステーションか装置でなければ false。</summary>
    public static bool TryFromEndpoint(string endpoint, [NotNullWhen(true)] out ContainerPlace? place)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        place = TransferPartnerReference.TryParseStation(endpoint, out var station) ? Station(station)
            : TransferPartnerReference.TryParseDevice(endpoint, out var device) ? Device(device)
            : null;
        return place is not null;
    }
}

/// <summary>ステーション。</summary>
public sealed record StationContainerPlace : ContainerPlace
{
    internal StationContainerPlace(StationSerialNumber station)
    {
        ArgumentNullException.ThrowIfNull(station);
        SerialNumber = station;
    }

    public StationSerialNumber SerialNumber { get; }

    public override string Endpoint => TransferPartnerReference.Of(SerialNumber);

    public override TransferPartner Partner => TransferPartner.Station(SerialNumber);

    public override string Name => SerialNumber.Value;
}

/// <summary>装置（所在は、どの装置にあるかまで。スロットや取り込み中は持たない）。</summary>
public sealed record DeviceContainerPlace : ContainerPlace
{
    internal DeviceContainerPlace(DeviceSerialNumber device)
    {
        ArgumentNullException.ThrowIfNull(device);
        SerialNumber = device;
    }

    public DeviceSerialNumber SerialNumber { get; }

    public override string Endpoint => TransferPartnerReference.Of(SerialNumber);

    public override TransferPartner Partner => TransferPartner.Device(SerialNumber);

    public override string Name => SerialNumber.Value;
}

/// <summary>入れ物の所在。</summary>
public abstract record ContainerLocation
{
    private protected ContainerLocation()
    {
    }
}

/// <summary>ステーションか装置にある。</summary>
public sealed record ContainerAt(ContainerPlace Place) : ContainerLocation;

/// <summary>AGV の中（積んだ搬送）。</summary>
public sealed record ContainerInAgv(TransportId LoadedBy) : ContainerLocation;

/// <summary>所在不明（人が現物を確かめて、所在を直すまで運ばない）。</summary>
public sealed record ContainerLost(ContainerLostReason Reason) : ContainerLocation;

/// <summary>入れ物を所在不明にしたわけ。</summary>
public enum ContainerLostReason
{
    /// <summary>受け渡しの完了で、相手が知らせた ID が、約束（許可で伝えた ID）と違った。</summary>
    IdMismatch,

    /// <summary>受け渡しの途中（許可を出して、完了を待っていた）で、搬送を取りやめた（どこまで受け渡したかわからない）。</summary>
    TransferInterrupted,

    /// <summary>再起動した（AGV の中にあったが、積んだ搬送が残らない）。</summary>
    Restarted,
}

/// <summary>入れ物の記録。</summary>
/// <param name="Kind">入れ物の種類（プレートの種類。上位が頼みに添えたもの）。</param>
/// <param name="RegisteredAt">記録を作った時刻。</param>
public sealed record ContainerRecord(ContainerId Id, PlateTypeId Kind, ContainerLocation Location, DateTimeOffset RegisteredAt);

/// <summary>
/// 入れ物を受け渡す場所の、登録の中身（受け渡しパネルと、受けられる入れ物の種類）。
/// </summary>
/// <param name="Accepts">受けられる入れ物の種類（ID の順）。</param>
public sealed record ContainerSite(ContainerPlace Place, PanelId Panel, IReadOnlyList<PlateTypeId> Accepts)
{
    public bool Equals(ContainerSite? other) => other is not null && Place == other.Place && Panel == other.Panel && Accepts.SequenceEqual(other.Accepts);

    public override int GetHashCode() => HashCode.Combine(Place, Panel);
}

/// <summary>
/// 入れ物を運ぶために要る、消耗品の構成の写し：登録してある入れ物の種類（プレートの種類）、入れ物を運ぶキャリアの種類、受け渡す場所。
/// </summary>
/// <param name="Kinds">登録してある入れ物の種類（ID の順）。</param>
/// <param name="Carrier">入れ物（プレート）を運ぶキャリアの種類。</param>
/// <param name="Sites">受け渡す場所（ステーション、装置の順。それぞれ ID の順）。</param>
public sealed record ContainerSetup(IReadOnlyList<PlateTypeId> Kinds, PlateCarrier Carrier, IReadOnlyList<ContainerSite> Sites)
{
    /// <summary>その場所の登録を探す。登録になければ false。</summary>
    public bool TryFindSite(ContainerPlace place, [NotNullWhen(true)] out ContainerSite? site)
    {
        site = Sites.FirstOrDefault(s => s.Place == place);
        return site is not null;
    }

    public bool Equals(ContainerSetup? other) => other is not null && Kinds.SequenceEqual(other.Kinds) && Carrier == other.Carrier && Sites.SequenceEqual(other.Sites);

    public override int GetHashCode() => HashCode.Combine(Kinds.Count, Carrier, Sites.Count);
}

/// <summary>知らない入れ物の記録を作った結果。</summary>
public enum ContainerRegisterResult
{
    /// <summary>その場所にあるものとして、記録を作った。</summary>
    Registered,

    /// <summary>同じ ID の入れ物が、もう記録にある（記録は作らない）。</summary>
    AlreadyRecorded,
}

/// <summary>入れ物の記録を変えた結果（取り除いた、など）。</summary>
public enum ContainerChangeResult
{
    Saved,

    /// <summary>その ID の入れ物は、記録にない。</summary>
    NotFound,
}

/// <summary>入れ物の所在を直した結果。</summary>
public enum ContainerCorrectionResult
{
    /// <summary>直した。</summary>
    Corrected,

    /// <summary>その ID の入れ物は、記録にない。</summary>
    NotFound,

    /// <summary>直せる入れ物でない（直せるのは、所在不明か AGV の中の入れ物だけ。ワークの所在の手直しと同じ）。</summary>
    NotCorrectable,

    /// <summary>直す先のステーションか装置が、登録にない。</summary>
    PlaceNotRegistered,
}

/// <summary>入れ物の受け渡しの許可を出さなかったわけ。</summary>
public enum ContainerTransferRefusal
{
    /// <summary>頼み（運ぶものの参照、受け渡しの相手）を読めない。</summary>
    RequestUnreadable,

    /// <summary>入れ物が、記録にない。</summary>
    ContainerNotFound,

    /// <summary>入れ物が、受け渡しの相手のところ（積むときは相手の場所、降ろすときはこの搬送の AGV の中）にない。</summary>
    ContainerNotThere,
}

/// <summary>
/// 入れ物の受け渡しの許可の中身：受け渡す入れ物の ID（積むときはステーションか装置にある入れ物、降ろすときは AGV の中の入れ物）。
/// 許可は、Equipment の受け渡しの窓口（<see cref="ITransferDesk"/>）から出す。
/// </summary>
public sealed record ContainerTransferContents(ContainerId Container) : TransferContents;

/// <summary>入れ物の受け渡しの完了で、相手（ステーションか装置）が知らせてくる中身：受け渡した入れ物の ID。</summary>
public sealed record ContainerTransferred(ContainerId Container) : TransferredItems;

/// <summary>
/// 入れ物の記録（消耗品のスタンダード）。上位の頼みの搬送の受け渡し（許可を出す、完了で所在を変えて照合する）も、ここが受け持つ。
/// </summary>
public interface IContainerLedger
{
    /// <summary>入れ物の記録（ID の順）。</summary>
    IReadOnlyList<ContainerRecord> Containers();

    /// <summary>入れ物を運ぶために要る、消耗品の構成の写し。</summary>
    ContainerSetup Setup();

    /// <summary>
    /// 知らない ID の入れ物を、その場所にあるものとして記録する（上位が、搬送元を添えて頼んだとき）。記録を作ったことは、所在の変化のイベントでは知らせない
    /// （頼みを受けた上位との連携が、報告する）。
    /// </summary>
    Task<ContainerRegisterResult> RegisterFoundAsync(ContainerId container, PlateTypeId kind, ContainerPlace place, CancellationToken cancellationToken);

    /// <summary>入れ物を記録から外す（上位が「外へ出た」と知らせた、人が画面で取り除いた）。外したことは、<see cref="ContainerRemoved"/> で知らせる。</summary>
    Task<ContainerChangeResult> RemoveAsync(ContainerId container, CancellationToken cancellationToken);

    /// <summary>
    /// 所在不明か AGV の中の入れ物の所在を、人が直す（画面から）。直したことは、所在の変化のイベントで知らせる。運んでいる途中の入れ物を直しても、その搬送は取りやめない。
    /// </summary>
    Task<ContainerCorrectionResult> CorrectPlaceAsync(ContainerId container, ContainerPlace place, CancellationToken cancellationToken);
}

/// <summary>入れ物の所在が変わった（積んだ、降ろした、所在不明にした、人が直した）。</summary>
public sealed record ContainerLocationChanged(EventMetadata Metadata, ContainerId Container, ContainerLocation Before, ContainerLocation After) : IIntegrationEvent;

/// <summary>入れ物を記録から外した。</summary>
/// <param name="LastLocation">外す前の所在。</param>
public sealed record ContainerRemoved(EventMetadata Metadata, ContainerId Container, ContainerLocation LastLocation) : IIntegrationEvent;

/// <summary>受け渡しの完了で、約束（許可で伝えた ID）と違う入れ物の ID が届いた（約束した入れ物を所在不明にした）。</summary>
public sealed record ContainerTransferMismatched(EventMetadata Metadata, TransportId Transport, ContainerId Expected, ContainerId Reported) : IIntegrationEvent;

/// <summary>記録と合わないので、入れ物の受け渡しの許可を出さなかった（搬送は、受け渡し待ちのまま止まる）。</summary>
/// <param name="Cargo">運ぶものの参照か、入れ物の ID。</param>
/// <param name="Partner">受け渡しの相手の参照。</param>
public sealed record ContainerTransferNotGranted(EventMetadata Metadata, TransportId Transport, string Cargo, string Partner, ContainerTransferRefusal Reason) : IIntegrationEvent;

/// <summary>入れ物の受け渡しの許可を、相手へ送れなかった（送り直さない）。</summary>
/// <param name="Partner">受け渡しの相手の名前。</param>
public sealed record ContainerTransferGrantFailed(EventMetadata Metadata, TransportId Transport, ContainerId Container, string Partner, string Error) : IIntegrationEvent;
