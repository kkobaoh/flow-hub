using FlowHub.Consumables.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Contracts;

/// <summary>上位の頼みの搬送を、配車に頼むときの要求元。この要求元の搬送のイベントだけを扱う。</summary>
public static class HostLinkTransports
{
    /// <summary>ワークの搬送の要求元（ワークの受け渡しは、ワークの管理が、この要求元の搬送も扱う）。</summary>
    public const string WorkRequester = "hostlink-works";

    /// <summary>消耗品の入れ物の搬送の要求元（入れ物の受け渡しは、消耗品の管理の入れ物の記録が、この要求元の搬送を扱う）。</summary>
    public const string ConsumableRequester = "hostlink-consumables";
}

/// <summary>
/// コマンド ID（上位が、頼みごとに付ける名前。同じコマンド ID の頼みがもう一度届いたら、2度運ばずに前の答えを返す）。前後の空白は落とす。
/// </summary>
public sealed record HostCommandId
{
    /// <summary>コマンド ID の長さの上限（DB に残すため）。</summary>
    public const int MaxLength = 100;

    /// <exception cref="ArgumentException">空か、空白だけのとき。<see cref="MaxLength"/> より長いとき。</exception>
    public HostCommandId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        var trimmed = value.Trim();
        if (trimmed.Length > MaxLength)
        {
            throw new ArgumentException($"コマンド ID は {MaxLength} 文字までです。", nameof(value));
        }

        Value = trimmed;
    }

    public string Value { get; }

    public override string ToString() => Value;
}

/// <summary>頼みに添えた搬送元（添えなくてもよい。添えなければ、このシステムが持つ所在から決める）。</summary>
public abstract record HostRequestedSource
{
    private protected HostRequestedSource()
    {
    }

    /// <summary>添えていない。</summary>
    public static HostRequestedSource NotGiven { get; } = new SourceNotGiven();

    /// <summary>添えた（装置かローダー）。</summary>
    public static HostRequestedSource At(WorkAcceptor place) => new SourceGiven(place);
}

/// <summary>搬送元を添えていない。</summary>
public sealed record SourceNotGiven : HostRequestedSource
{
    internal SourceNotGiven()
    {
    }
}

/// <summary>搬送元を添えた。</summary>
public sealed record SourceGiven : HostRequestedSource
{
    internal SourceGiven(WorkAcceptor place)
    {
        ArgumentNullException.ThrowIfNull(place);
        Place = place;
    }

    public WorkAcceptor Place { get; }
}

/// <summary>頼みに添えた必要時刻（添えなければ、頼みを受けた時刻）。</summary>
public abstract record HostNeededBy
{
    private protected HostNeededBy()
    {
    }

    /// <summary>添えていない。</summary>
    public static HostNeededBy NotGiven { get; } = new NeededByNotGiven();

    public static HostNeededBy At(DateTimeOffset at) => new NeededByGiven(at);
}

/// <summary>必要時刻を添えていない。</summary>
public sealed record NeededByNotGiven : HostNeededBy
{
    internal NeededByNotGiven()
    {
    }
}

/// <summary>必要時刻を添えた。</summary>
public sealed record NeededByGiven : HostNeededBy
{
    internal NeededByGiven(DateTimeOffset at)
    {
        Time = at;
    }

    public DateTimeOffset Time { get; }
}

/// <summary>
/// 上位からの、ワークの搬送の頼み（1往復ぶん。ワークは1個）。docs/domain/host-link.md「上位からの搬送の頼み」。
/// </summary>
/// <param name="Command">コマンド ID。</param>
/// <param name="Work">運ぶワークの ID。</param>
/// <param name="Destination">搬送先（装置かローダー）。</param>
public sealed record HostWorkTransportRequest(HostCommandId Command, WorkId Work, WorkAcceptor Destination)
{
    /// <summary>搬送元（添えなければ、所在から決める。添えてあれば、所在と合うかを確かめる）。</summary>
    public HostRequestedSource Source { get; init; } = HostRequestedSource.NotGiven;

    /// <summary>優先度（1 が一番先。添えなければ順位なし）。</summary>
    public WorkPriority Priority { get; init; } = WorkPriority.None;

    /// <summary>必要時刻（添えなければ、頼みを受けた時刻）。</summary>
    public HostNeededBy NeededBy { get; init; } = HostNeededBy.NotGiven;
}

/// <summary>頼みへの答え。</summary>
public abstract record HostRequestAnswer
{
    private protected HostRequestAnswer()
    {
    }
}

/// <summary>受けた（待っているなら、そのわけも）。</summary>
/// <param name="Waiting">待っているわけ（待っていなければ <see cref="HostWaitingReason.NotWaiting"/>）。</param>
public sealed record HostRequestAccepted(HostWaitingReason Waiting) : HostRequestAnswer;

/// <summary>断った。</summary>
public sealed record HostRequestRefused(HostRequestRefusal Reason) : HostRequestAnswer;

/// <summary>頼みを断るわけ（docs/domain/host-link.md「上位からの搬送の頼み」）。</summary>
public enum HostRequestRefusal
{
    /// <summary>読めない頼み（通信の形を読む窓口が返す）。</summary>
    Unreadable,

    /// <summary>その種類の搬送は、上位と連携していない（通信の形を読む窓口が返す）。</summary>
    NotLinked,

    /// <summary>同じコマンド ID で、中身が違う。</summary>
    CommandIdReused,

    /// <summary>知らない ID で、搬送元を添えていない。</summary>
    UnknownWorkWithoutSource,

    /// <summary>添えた搬送元が、所在と合わない。</summary>
    SourceMismatch,

    /// <summary>運ぶものが、所在不明・要確認、または AGV の中。</summary>
    WorkNotTransportable,

    /// <summary>同じものを運ぶ搬送が、もうある。</summary>
    AlreadyInTransport,

    /// <summary>搬送先が登録にない（受け渡しパネルか、ワークの設定がない）。</summary>
    DestinationNotRegistered,

    /// <summary>搬送先が、そのワークを受けられない（形が合わない。搬送先が、今いるところと同じ）。</summary>
    DestinationCannotAccept,

    /// <summary>キャリアに入らない数、種類の混ざった頼み（ワークは1個ずつなので、ワークの頼みでは返さない）。</summary>
    TooManyOrMixed,

    /// <summary>搬送元が登録にない（受け渡しパネルか、ワークの設定がないので、ワークの形がわからない）。</summary>
    SourceNotRegistered,

    /// <summary>そのワークの形を運ぶキャリアの種類を、まだ決めていない（消耗品の入れ物では、プレートを運ぶキャリアの種類）。</summary>
    CarrierNotDecided,

    /// <summary>消耗品の入れ物だけ：知らない入れ物の種類（プレートの種類が登録にない）。</summary>
    UnknownKind,

    /// <summary>消耗品の入れ物だけ：頼みに添えた入れ物の種類が、記録の種類と違う。</summary>
    KindMismatch,
}

/// <summary>搬送が待っているわけ。</summary>
public enum HostWaitingReason
{
    /// <summary>待っていない。</summary>
    NotWaiting,

    /// <summary>運転状態が停止（スタートにしたら運ぶ）。</summary>
    OperationStopped,

    /// <summary>そのキャリアの種類で、システムが動かせる AGV が1台もいない。</summary>
    NoAgvForCarrier,

    /// <summary>そのキャリアの種類の AGV はいるが、特殊消耗品受け渡しパネルを走れるものがいない。</summary>
    NoAgvForSpecialTransfer,

    /// <summary>運べる AGV はいるが、位置のわかるどの AGV からも、搬送元へ行けない。</summary>
    NoRoute,

    /// <summary>
    /// 搬送先の装置が「受け入れできる」と知らせていない（コネクテッド。積まずに待ち、知らせが来たら運ぶ。docs/domain/host-link.md「コネクテッドの中身」）。
    /// </summary>
    DestinationNotAccepting,

    /// <summary>
    /// 搬送元の装置から、そのワークの「加工が終わった」がまだ来ていない（コネクテッド。配車へ頼まずに待ち、知らせが来たら運ぶ）。
    /// </summary>
    SourceNotFinished,
}

/// <summary>取りやめの頼みの結果（画面の取りやめと同じ決まり）。</summary>
public enum HostCancelResult
{
    /// <summary>取りやめた。</summary>
    Canceled,

    /// <summary>受け渡しの途中なので、受け渡しを終えてから（キャリアを上げたところで）止める。</summary>
    StoppingAfterTransfer,

    /// <summary>搬送先で受け渡しの許可を出したあとなので、最後まで終えて完了にする（ものが搬送先に届く）。</summary>
    CompletingTransport,

    /// <summary>取りやめられない（中断した、終わった、取りやめた搬送）。</summary>
    NotCancelable,

    /// <summary>知らない頼み（そのコマンド ID の頼みを受けていない）。</summary>
    UnknownCommand,
}

/// <summary>
/// 画面から、待たせている頼み（コネクテッド：装置の知らせを待っていて、まだ配車へ頼んでいない頼み）を取りやめた結果
/// （docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」の 4）。
/// </summary>
public enum HostHeldCancelResult
{
    /// <summary>取りやめた（上位へ「取りやめた」と報告する）。</summary>
    Canceled,

    /// <summary>待たせている頼みではない（もう配車へ頼んだ、または、もう終わった）。配車へ頼んだ頼みは、搬送の番号で取りやめる。</summary>
    NotHeld,

    /// <summary>知らない頼み（そのコマンド ID の頼みを受けていない）。</summary>
    UnknownCommand,
}

/// <summary>「物が外へ出た」の知らせを受けた結果。</summary>
public enum HostTakenOutResult
{
    /// <summary>記録から外した。</summary>
    Removed,

    /// <summary>その ID のワークは、記録にない。</summary>
    UnknownWork,
}

/// <summary>搬送の進み具合（docs/domain/host-link.md「上位への報告」）。</summary>
public enum HostTransportProgress
{
    /// <summary>受けた。</summary>
    Accepted,

    /// <summary>AGV を割り当てた。</summary>
    AgvAssigned,

    /// <summary>積んだ。</summary>
    Loaded,

    /// <summary>降ろした。</summary>
    Unloaded,

    /// <summary>終わった。</summary>
    Completed,

    /// <summary>中断した。</summary>
    Interrupted,

    /// <summary>取りやめた。</summary>
    Canceled,

    /// <summary>待っている（わけを添える）。</summary>
    Waiting,
}

/// <summary>運転状態。</summary>
public enum HostOperationState
{
    Started,

    Stopped,
}

/// <summary>物（ワーク、消耗品の入れ物）のいるところの種類（上位に答える形）。</summary>
public enum HostWorkPlaceKind
{
    Loader,

    Device,

    /// <summary>ステーション（消耗品の入れ物だけ）。</summary>
    Station,

    /// <summary>AGV の中。</summary>
    Agv,

    /// <summary>所在不明。</summary>
    Unknown,

    /// <summary>システムの外（記録にない。まだ入っていないか、外へ出た）。</summary>
    Outside,
}

/// <summary>
/// 物のいるところ（上位に答える形）。ワークの所在にも、消耗品の入れ物の所在にも使う（報告と問い合わせで、同じ形にするため。
/// docs/domain/host-link.md「消耗品のスタンダード」の 9）。
/// </summary>
public sealed record HostWorkPlace
{
    private HostWorkPlace(HostWorkPlaceKind kind, string serialNumber)
    {
        Kind = kind;
        SerialNumber = serialNumber;
    }

    public HostWorkPlaceKind Kind { get; }

    /// <summary>ローダーか装置かステーションのシリアルナンバー（ほかの種類では空）。</summary>
    public string SerialNumber { get; }

    public static HostWorkPlace Agv { get; } = new(HostWorkPlaceKind.Agv, string.Empty);

    public static HostWorkPlace Unknown { get; } = new(HostWorkPlaceKind.Unknown, string.Empty);

    public static HostWorkPlace Outside { get; } = new(HostWorkPlaceKind.Outside, string.Empty);

    /// <summary>種類とシリアルナンバーから作る（DB から戻すときにも使う）。</summary>
    /// <exception cref="ArgumentException">ローダーか装置かステーションなのにシリアルナンバーが空、ほかの種類なのにシリアルナンバーがあるとき。</exception>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値の種類のとき。</exception>
    public static HostWorkPlace Of(HostWorkPlaceKind kind, string serialNumber)
    {
        ArgumentNullException.ThrowIfNull(serialNumber);
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "決めていない値の、いるところの種類です。");
        }

        var named = kind is HostWorkPlaceKind.Loader or HostWorkPlaceKind.Device or HostWorkPlaceKind.Station;
        if (named == string.IsNullOrWhiteSpace(serialNumber))
        {
            throw new ArgumentException("シリアルナンバーは、ローダーか装置かステーションのときだけ付けます。", nameof(serialNumber));
        }

        return new(kind, serialNumber.Trim());
    }

    /// <summary>消耗品の入れ物の所在から。</summary>
    /// <exception cref="ArgumentOutOfRangeException">知らない所在のとき。</exception>
    public static HostWorkPlace Of(ContainerLocation location) => location switch
    {
        ContainerAt { Place: var place } => Of(place),
        ContainerInAgv => Agv,
        ContainerLost => Unknown,
        _ => throw new ArgumentOutOfRangeException(nameof(location), location, "知らない、入れ物の所在です。"),
    };

    /// <summary>入れ物を受け渡す場所（ステーションか装置）から。</summary>
    /// <exception cref="ArgumentOutOfRangeException">知らない場所のとき。</exception>
    public static HostWorkPlace Of(ContainerPlace place) => place switch
    {
        StationContainerPlace { SerialNumber: var station } => new(HostWorkPlaceKind.Station, station.Value),
        DeviceContainerPlace { SerialNumber: var device } => new(HostWorkPlaceKind.Device, device.Value),
        _ => throw new ArgumentOutOfRangeException(nameof(place), place, "知らない、入れ物を受け渡す場所です。"),
    };

    /// <summary>ワークの所在から。</summary>
    /// <exception cref="ArgumentOutOfRangeException">知らない所在のとき。</exception>
    public static HostWorkPlace Of(WorkLocation location) => location switch
    {
        OnLoader { Loader: var loader } => new(HostWorkPlaceKind.Loader, loader.Value),
        OnDevice { Device: var device } => new(HostWorkPlaceKind.Device, device.Value),
        InAgv => Agv,
        WorkLocationUnknown => Unknown,
        _ => throw new ArgumentOutOfRangeException(nameof(location), location, "知らないワークの所在です。"),
    };

    /// <summary>装置かローダーから。</summary>
    /// <exception cref="ArgumentOutOfRangeException">知らない種類の相手のとき。</exception>
    public static HostWorkPlace Of(WorkAcceptor place) => place switch
    {
        LoaderAcceptor { SerialNumber: var loader } => new(HostWorkPlaceKind.Loader, loader.Value),
        DeviceAcceptor { SerialNumber: var device } => new(HostWorkPlaceKind.Device, device.Value),
        _ => throw new ArgumentOutOfRangeException(nameof(place), place, "知らない、受け入れる相手です。"),
    };
}

/// <summary>今ある搬送（上位の頼みで受けて、まだ終わっていないもの）。</summary>
/// <param name="Work">運ぶワークの ID（頼みのときの ID）。</param>
/// <param name="Waiting">待っているわけ（進み具合が「待っている」のときだけ）。</param>
public sealed record HostTransportStatus(HostCommandId Command, WorkId Work, HostWorkPlace Source, HostWorkPlace Destination, HostTransportProgress Progress, HostWaitingReason Waiting);

/// <summary>ワークの所在。</summary>
public sealed record HostWorkLocation(WorkId Work, HostWorkPlace Place);

/// <summary>全体の状態。</summary>
public sealed record HostSystemStatus(HostOperationState Operation);

/// <summary>
/// AGV の位置と様子（上位の「AGV の一覧」の問い合わせに答える形。docs/domain/host-link.md「上位への報告」）。中身は、交通整理が公開している AGV の様子。
/// </summary>
/// <param name="Agv">AGV の ID。</param>
/// <param name="Position">今の位置（パネルと向き。わからないこともある）。</param>
/// <param name="State">状態（待機中、走行中、緊急停止中、異常など）。</param>
/// <param name="Control">コントロールステータス（オート、割り当て停止、マニュアル、ロック、切り離し）。</param>
/// <param name="Battery">最後に届いた充電残量（まだ届いていないこともある）。</param>
/// <param name="Charging">充電しているか。</param>
/// <param name="ContactMaybeLost">通信が切れているおそれがあるか。</param>
public sealed record HostAgvStatus(
    AgvSerialNumber Agv, AgvPosition Position, AgvState State, ControlStatus Control, BatteryLevel Battery, AgvChargingStatus Charging, bool ContactMaybeLost);

/// <summary>
/// 上位との連携の窓口（ワーク）。上位からの搬送の頼み・取りやめ・「物が外へ出た」の知らせを受け、問い合わせに答える。
/// 通信の形（JSON、HTTP）は、外部との窓口（Gateway）が受け持つ。
/// </summary>
public interface IHostWorkLink
{
    /// <summary>搬送の頼み。受けたら配車へ頼み、断るならわけを返す。同じコマンド ID の頼みは、中身が同じなら前の答えを返す。</summary>
    Task<HostRequestAnswer> RequestTransportAsync(HostWorkTransportRequest request, CancellationToken cancellationToken);

    /// <summary>取りやめの頼み（画面の取りやめと同じ決まり）。</summary>
    Task<HostCancelResult> CancelAsync(HostCommandId command, CancellationToken cancellationToken);

    /// <summary>ワークがシステムの外へ出た（取り出された）。記録から外す（搬送の途中のものの扱いは、画面の「取り除いた」と同じ）。</summary>
    Task<HostTakenOutResult> ReportTakenOutAsync(WorkId work, CancellationToken cancellationToken);

    /// <summary>今ある搬送（受けた順）。</summary>
    IReadOnlyList<HostTransportStatus> Transports();

    /// <summary>ワークの所在（ID の順）。</summary>
    IReadOnlyList<HostWorkLocation> WorkLocations();

    /// <summary>AGV の一覧（位置と様子。ID の順）。AGV の位置は、変わるたびには報告しないので、ここで答える。</summary>
    IReadOnlyList<HostAgvStatus> Agvs();

    /// <summary>全体の状態（運転のスタートと停止）。</summary>
    HostSystemStatus SystemStatus();
}
