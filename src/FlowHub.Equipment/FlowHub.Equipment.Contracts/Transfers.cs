using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Equipment.Contracts;

/// <summary>受け渡しの相手（装置、ステーション、ローダー）。</summary>
public abstract record TransferPartner
{
    private protected TransferPartner()
    {
    }

    public static TransferPartner Device(DeviceSerialNumber device) => new DeviceTransferPartner(device);

    public static TransferPartner Station(StationSerialNumber station) => new StationTransferPartner(station);

    public static TransferPartner Loader(LoaderSerialNumber loader) => new LoaderTransferPartner(loader);
}

/// <summary>装置。</summary>
public sealed record DeviceTransferPartner : TransferPartner
{
    internal DeviceTransferPartner(DeviceSerialNumber device)
    {
        ArgumentNullException.ThrowIfNull(device);
        SerialNumber = device;
    }

    public DeviceSerialNumber SerialNumber { get; }
}

/// <summary>ステーション。</summary>
public sealed record StationTransferPartner : TransferPartner
{
    internal StationTransferPartner(StationSerialNumber station)
    {
        ArgumentNullException.ThrowIfNull(station);
        SerialNumber = station;
    }

    public StationSerialNumber SerialNumber { get; }
}

/// <summary>ローダー。</summary>
public sealed record LoaderTransferPartner : TransferPartner
{
    internal LoaderTransferPartner(LoaderSerialNumber loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        SerialNumber = loader;
    }

    public LoaderSerialNumber SerialNumber { get; }
}

/// <summary>
/// 受け渡しの許可の中身（何を出し入れするか）。中身は使う側（消耗品の管理、ワークの管理）が、この型を継いで決める。
/// </summary>
public abstract record TransferContents
{
    protected TransferContents()
    {
    }
}

/// <summary>
/// 受け渡しの完了で、相手が知らせてくる中身（何を出し入れしたか）。中身は使う側が、この型を継いで決める。
/// </summary>
public abstract record TransferredItems
{
    protected TransferredItems()
    {
    }
}

/// <summary>
/// 受け渡しの相手（装置、ステーション、ローダー）に、許可を出すポート（docs/domain/traffic.md「受け渡しの手順」）。やり取りの方式は未定（未決事項）。
/// 相手は、受け渡しを終えたら、出し入れしたものを付けて完了を知らせてくる（<see cref="ITransferDesk.ReportTransferCompletedAsync"/>）。
/// </summary>
/// <remarks>
/// 待つ時間の上限は、許可を頼んだ側（消耗品の管理、ワークの管理）が、<c>CancellationToken</c> に時間切れを付けて決める。受け渡しの窓口は、
/// 受け取ったトークンをそのまま渡し、自分では時間を決めない。実装は、トークンが取り消されたら待つのをやめる（R10。2026-12-21）。
/// </remarks>
public interface ITransferGateway
{
    Task GrantTransferAsync(TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken);
}

/// <summary>受け渡しの完了を受けた結果。</summary>
public enum TransferReportResult
{
    /// <summary>許可を出した要求元へ届けた（<see cref="TransferReported"/>）。</summary>
    Delivered,

    /// <summary>
    /// 同じ完了がもう一度届いたので、許可を出した要求元へ届け直した（<see cref="TransferReported"/>）。届け先は重なりを捨てるので、済んだものには何も起きない。
    /// 残せずに戻したものは、はじめから扱われる（2026-12-11 に決定）。
    /// </summary>
    Redelivered,

    /// <summary>その搬送のその向きには、許可を出していない。</summary>
    NotGranted,
}

/// <summary>
/// 受け渡しの窓口（通信の口）。受け渡しの相手へ許可を出し、完了を受けて、許可を出した要求元へ届ける（2026-12-09 に決定。作業計画の WK-6）。
/// 何を許可するかの判断と、完了で所在を変えることは、使う側（消耗品の管理、ワークの管理）が受け持つ。
/// </summary>
public interface ITransferDesk
{
    /// <summary>
    /// 受け渡しの相手に許可を出す。許可を覚えてから送る（送れなかったら、例外をそのまま伝える。覚えた許可は残し、送り直さない。基本の原則3）。
    /// </summary>
    /// <param name="requester">許可を出した要求元（配車の搬送の要求元と同じ）。完了は、この要求元へ届ける。</param>
    Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken);

    /// <summary>
    /// 相手から、受け渡しの完了が届いた。許可を出した要求元へ、<see cref="TransferReported"/> で届ける。
    /// 同じ完了がもう一度届いたら、届け直す（<see cref="TransferReportResult.Redelivered"/>。届け先は重なりを捨てる）。
    /// </summary>
    /// <param name="side">積んだか、降ろしたか（1つの搬送に、積むと降ろすの2回の受け渡しがある）。</param>
    Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken);
}

/// <summary>
/// 受け渡しの完了が届いた（許可を出した要求元へ届ける）。要求元は、所在を変えてから、配車に受け渡しを終えたことを伝える。
/// </summary>
public sealed record TransferReported(EventMetadata Metadata, TransportId Transport, string Requester, TransferPartner Partner, TransferSide Side, TransferredItems Transferred) : IIntegrationEvent;
