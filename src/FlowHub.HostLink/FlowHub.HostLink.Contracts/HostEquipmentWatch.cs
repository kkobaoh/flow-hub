using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Contracts;

// ワークのコネクテッド：装置とローダーの知らせを、受けるだけ受けて覚える（docs/domain/host-link.md「コネクテッドの中身」）。
// 知らせは、見える化と、手前で待たせる判断に使う。知らせだけでは物を運ばず、ワークの記録と所在も変えない。装置には指示を出さない。

/// <summary>装置かローダーの知らせを受けた結果。</summary>
public enum HostSignalResult
{
    /// <summary>覚えた。</summary>
    Recorded,

    /// <summary>もう覚えてある（重なって届いた）。覚えは変えない。</summary>
    AlreadyRecorded,

    /// <summary>ワークの設定のない装置か、登録にない・設定のないローダーなので、覚えなかった。</summary>
    NotWorkEquipment,

    /// <summary>
    /// そのワークは、記録では、その装置（ローダー）の上にない（遅れて届いた知らせ、など）。ワークのことは覚えない（推測で直さない）。
    /// 知らせを送る相手だということは覚える。
    /// </summary>
    WorkNotThere,

    /// <summary>装置とローダーの知らせを受けないモード（スタンダード）なので、捨てた。</summary>
    NotWatching,
}

/// <summary>
/// 装置とローダーの知らせを受ける口（コネクテッド）。今ある、ワークの装置とローダーの知らせ（受け入れできる、加工が終わった、入庫した、取り出された）と同じ中身を受ける。
/// 通信の形は、外の相手との窓口（今は、仮の相手）が受け持つ。
/// </summary>
public interface IHostEquipmentSignals
{
    /// <summary>装置の「受け入れできる」（知らせ1回で、ワークを1個。まだ使っていない同じ知らせがあれば、1回とみなす）。</summary>
    Task<HostSignalResult> ReportDeviceAcceptingAsync(DeviceSerialNumber device, CancellationToken cancellationToken);

    /// <summary>装置の「加工が終わった」（ワークの ID が添えられて届く）。</summary>
    Task<HostSignalResult> ReportProcessingFinishedAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken);

    /// <summary>ローダーの「出庫を受け入れできる」。</summary>
    Task<HostSignalResult> ReportLoaderAcceptingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken);

    /// <summary>ローダーの「入庫した」。覚えて見える化に使うだけで、ワークの記録は作らない（記録を作るのは、上位の頼み）。</summary>
    Task<HostSignalResult> ReportEnteredAsync(LoaderSerialNumber loader, ReadWorkId read, CancellationToken cancellationToken);

    /// <summary>ローダーの「取り出された」。覚えて見える化に使うだけで、ワークの記録は外さない（外すのは、上位の「外へ出た」の知らせ）。</summary>
    Task<HostSignalResult> ReportTakenOutAsync(LoaderSerialNumber loader, WorkId work, CancellationToken cancellationToken);
}

/// <summary>
/// 相手（装置かローダー）から受けたことのある、知らせの種類（docs/domain/host-link.md「待たせ方」）。知らせを受けたことのある相手は、どちらかは受けているので、
/// 「どちらも受けていない」はない（そのときは、知らせをまだ一度も受けていない相手）。
/// </summary>
public enum HostHeardSignals
{
    /// <summary>「受け入れできる」（ローダーは「出庫を受け入れできる」）だけを、受けたことがある。</summary>
    AcceptanceOnly,

    /// <summary>ワークの知らせ（装置は「加工が終わった」、ローダーは「入庫した」「取り出された」）だけを、受けたことがある。</summary>
    WorkOnly,

    /// <summary>どちらも、受けたことがある。</summary>
    Both,
}

/// <summary>受けたことのある知らせの種類の読み方。</summary>
public static class HostHeardSignalsReading
{
    /// <summary>「受け入れできる」を、受けたことがあるか。</summary>
    /// <exception cref="ArgumentOutOfRangeException">知らない値のとき。</exception>
    public static bool IncludesAcceptance(this HostHeardSignals signals) => signals switch
    {
        HostHeardSignals.AcceptanceOnly or HostHeardSignals.Both => true,
        HostHeardSignals.WorkOnly => false,
        _ => throw new ArgumentOutOfRangeException(nameof(signals), signals, "知らない、知らせの種類です。"),
    };

    /// <summary>ワークの知らせ（装置の「加工が終わった」）を、受けたことがあるか。</summary>
    /// <exception cref="ArgumentOutOfRangeException">知らない値のとき。</exception>
    public static bool IncludesWork(this HostHeardSignals signals) => signals switch
    {
        HostHeardSignals.WorkOnly or HostHeardSignals.Both => true,
        HostHeardSignals.AcceptanceOnly => false,
        _ => throw new ArgumentOutOfRangeException(nameof(signals), signals, "知らない、知らせの種類です。"),
    };

    /// <summary>「受け入れできる」も受けた、にする。</summary>
    public static HostHeardSignals WithAcceptance(this HostHeardSignals signals) => signals.IncludesWork() ? HostHeardSignals.Both : HostHeardSignals.AcceptanceOnly;

    /// <summary>ワークの知らせも受けた、にする。</summary>
    public static HostHeardSignals WithWork(this HostHeardSignals signals) => signals.IncludesAcceptance() ? HostHeardSignals.Both : HostHeardSignals.WorkOnly;
}

/// <summary>装置の様子（知らせから覚えたもの）。成り立たない組み合わせを作れないよう、型で分ける。</summary>
public abstract record HostDeviceCondition
{
    private protected HostDeviceCondition()
    {
    }

    /// <summary>知らせを、まだ一度も受けていない（待たせずに、スタンダードと同じに運ぶ）。</summary>
    public static HostDeviceCondition NeverHeard { get; } = new HostDeviceNeverHeard();

    /// <summary>知らせを受けたことがある。</summary>
    /// <param name="signals">
    /// 受けたことのある知らせの種類（「受け入れできる」と「加工が終わった」）。受けたことのない種類の知らせは、待たない（スタンダードと同じに運ぶ）。
    /// </param>
    /// <param name="accepting">まだ使っていない「受け入れできる」の知らせがあるか。</param>
    /// <param name="processing">加工中のワーク（装置の上にあって、「加工が終わった」がまだ来ていないもの。ID の順）。</param>
    /// <param name="finished">加工が終わって、取りに来るのを待っているワーク（ID の順）。</param>
    /// <exception cref="ArgumentException">受けたことのない種類の知らせを、覚えているとき。</exception>
    public static HostDeviceCondition Heard(HostHeardSignals signals, bool accepting, IEnumerable<WorkId> processing, IEnumerable<WorkId> finished) =>
        new HostDeviceHeard(signals, accepting, processing, finished);
}

/// <summary>知らせを、まだ一度も受けていない装置。</summary>
public sealed record HostDeviceNeverHeard : HostDeviceCondition
{
    internal HostDeviceNeverHeard()
    {
    }
}

/// <summary>
/// 知らせを受けたことがある装置の様子。受けたことのある知らせの種類（<see cref="Signals"/>）ごとに、待たせるかが決まる。持てる数が 2 以上の装置では、「受け入れできる」「加工中」「加工が終わった」が同時に成り立つので、それぞれを持つ。
/// どれもなければ、空で、まだ「受け入れできる」と知らせていない（受け入れできない）。
/// </summary>
public sealed record HostDeviceHeard : HostDeviceCondition
{
    internal HostDeviceHeard(HostHeardSignals signals, bool accepting, IEnumerable<WorkId> processing, IEnumerable<WorkId> finished)
    {
        ArgumentNullException.ThrowIfNull(processing);
        ArgumentNullException.ThrowIfNull(finished);
        Signals = signals;
        Accepting = accepting;
        Processing = [.. processing.OrderBy(w => w.Value, StringComparer.Ordinal)];
        Finished = [.. finished.OrderBy(w => w.Value, StringComparer.Ordinal)];
        if (accepting && !signals.IncludesAcceptance())
        {
            throw new ArgumentException("「受け入れできる」を受けたことのない装置が、「受け入れできる」の知らせを持つことはありません。", nameof(accepting));
        }

        if (Finished.Count > 0 && !signals.IncludesWork())
        {
            throw new ArgumentException("「加工が終わった」を受けたことのない装置が、加工が終わったワークを持つことはありません。", nameof(finished));
        }
    }

    /// <summary>受けたことのある知らせの種類。</summary>
    public HostHeardSignals Signals { get; }

    /// <summary>まだ使っていない「受け入れできる」の知らせがあるか（運ぶ途中の搬送が押さえているものも含む）。</summary>
    public bool Accepting { get; }

    /// <summary>加工中のワーク。</summary>
    public IReadOnlyList<WorkId> Processing { get; }

    /// <summary>加工が終わって、取りに来るのを待っているワーク。</summary>
    public IReadOnlyList<WorkId> Finished { get; }

    public bool Equals(HostDeviceHeard? other) =>
        other is not null && Signals == other.Signals && Accepting == other.Accepting && Processing.SequenceEqual(other.Processing) && Finished.SequenceEqual(other.Finished);

    public override int GetHashCode() => HashCode.Combine(Signals, Accepting, Processing.Count, Finished.Count);
}

/// <summary>装置ごとの様子（画面の見える化に使う）。</summary>
public sealed record HostDeviceWatch(DeviceSerialNumber Device, HostDeviceCondition Condition);

/// <summary>ローダーの様子（知らせから覚えたもの。見える化に使うだけで、搬送を待たせない）。</summary>
public abstract record HostLoaderCondition
{
    private protected HostLoaderCondition()
    {
    }

    /// <summary>知らせを、まだ一度も受けていない。</summary>
    public static HostLoaderCondition NeverHeard { get; } = new HostLoaderNeverHeard();

    /// <summary>知らせを受けたことがある。</summary>
    /// <param name="accepting">まだ使っていない「出庫を受け入れできる」の知らせがあるか。</param>
    /// <param name="entered">「入庫した」と知らせてきて、まだ運び出されても取り出されてもいないワーク（ID の順）。</param>
    public static HostLoaderCondition Heard(bool accepting, IEnumerable<WorkId> entered) => new HostLoaderHeard(accepting, entered);
}

/// <summary>知らせを、まだ一度も受けていないローダー。</summary>
public sealed record HostLoaderNeverHeard : HostLoaderCondition
{
    internal HostLoaderNeverHeard()
    {
    }
}

/// <summary>知らせを受けたことがあるローダーの様子。</summary>
public sealed record HostLoaderHeard : HostLoaderCondition
{
    internal HostLoaderHeard(bool accepting, IEnumerable<WorkId> entered)
    {
        ArgumentNullException.ThrowIfNull(entered);
        Accepting = accepting;
        Entered = [.. entered.OrderBy(w => w.Value, StringComparer.Ordinal)];
    }

    /// <summary>まだ使っていない「出庫を受け入れできる」の知らせがあるか。</summary>
    public bool Accepting { get; }

    /// <summary>「入庫した」と知らせてきて、まだ運び出されても取り出されてもいないワーク。</summary>
    public IReadOnlyList<WorkId> Entered { get; }

    public bool Equals(HostLoaderHeard? other) => other is not null && Accepting == other.Accepting && Entered.SequenceEqual(other.Entered);

    public override int GetHashCode() => HashCode.Combine(Accepting, Entered.Count);
}

/// <summary>ローダーごとの様子（画面の見える化に使う）。</summary>
public sealed record HostLoaderWatch(LoaderSerialNumber Loader, HostLoaderCondition Condition);

/// <summary>
/// 装置とローダーの知らせから覚えた様子（コネクテッドの見える化）。ワークの設定のある装置と、設定のあるローダーを、シリアルナンバーの順に並べる。
/// </summary>
public sealed record HostEquipmentWatch
{
    public HostEquipmentWatch(IEnumerable<HostDeviceWatch> devices, IEnumerable<HostLoaderWatch> loaders)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(loaders);
        Devices = [.. devices.OrderBy(d => d.Device.Value, StringComparer.Ordinal)];
        Loaders = [.. loaders.OrderBy(l => l.Loader.Value, StringComparer.Ordinal)];
    }

    /// <summary>何も見ていない（スタンダード。装置とローダーの知らせを受けない）。</summary>
    public static HostEquipmentWatch Nothing { get; } = new([], []);

    public IReadOnlyList<HostDeviceWatch> Devices { get; }

    public IReadOnlyList<HostLoaderWatch> Loaders { get; }

    public bool Equals(HostEquipmentWatch? other) => other is not null && Devices.SequenceEqual(other.Devices) && Loaders.SequenceEqual(other.Loaders);

    public override int GetHashCode() => HashCode.Combine(Devices.Count, Loaders.Count);
}

/// <summary>
/// 上位の頼みを、配車へ頼まずに待たせた（搬送先の装置が受け入れできない、搬送元の加工が終わっていない）。わけをログに残すために知らせる（基本の原則5）。
/// </summary>
/// <param name="Reason">待っているわけ。</param>
/// <param name="Detail">判断のわけ（どの装置の、どの知らせを待っているか）。</param>
public sealed record HostTransportHeldBack(EventMetadata Metadata, HostCommandId Command, WorkId Work, HostWaitingReason Reason, string Detail) : IIntegrationEvent;

/// <summary>
/// 待たせていた上位の頼みを、配車へ頼んだ（待っていた知らせが来た。または、待たせる期限を過ぎた）。選んだわけをログに残すために知らせる。
/// 期限を過ぎて運ぶときは、画面のメッセージでも知らせる（docs/domain/host-link.md「待たせる期限」）。
/// </summary>
/// <param name="Basis">配車へ頼むことにしたもと（知らせが来た、待たせる期限を過ぎた）。</param>
/// <param name="Detail">選んだわけ。</param>
public sealed record HostTransportReleased(EventMetadata Metadata, HostCommandId Command, WorkId Work, HostReleaseBasis Basis, string Detail) : IIntegrationEvent;

/// <summary>待たせていた頼みを、配車へ頼むことにしたもと。</summary>
public enum HostReleaseBasis
{
    /// <summary>待っていた知らせが来た（知らせを待たなくてよい相手だった、を含む）。</summary>
    SignalsReady,

    /// <summary>待たせる期限を過ぎた（知らせは来ていないが、スタンダードと同じに運ぶ）。</summary>
    HoldLimitPassed,
}

/// <summary>
/// 頼みを待たせる決めごと（設定で決める。ワークのコネクテッド。docs/domain/host-link.md「待たせる期限」）。
/// </summary>
public sealed record HostHoldSettings
{
    /// <param name="holdLimit">待たせる期限（頼みを受けた時刻から数える）。過ぎたら、知らせを待たずに、スタンダードと同じに運ぶ。</param>
    /// <exception cref="ArgumentOutOfRangeException">時間が 0 以下のとき。</exception>
    public HostHoldSettings(TimeSpan holdLimit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(holdLimit, TimeSpan.Zero);
        HoldLimit = holdLimit;
    }

    /// <summary>待たせる期限の既定値（30 分）。</summary>
    public static TimeSpan DefaultHoldLimit => TimeSpan.FromMinutes(30);

    /// <summary>既定：30 分待たせたら、運ぶ。</summary>
    public static HostHoldSettings Default => new(DefaultHoldLimit);

    /// <summary>待たせる期限（頼みを受けた時刻から数える）。</summary>
    public TimeSpan HoldLimit { get; }
}
