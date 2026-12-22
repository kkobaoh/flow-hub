using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Works.Contracts;

/// <summary>
/// ワークの受け渡しの許可の中身：受け渡すワークの ID（積むときは装置かローダーの上のワーク、降ろすときは AGV の中のワーク）。
/// 許可は、Equipment の受け渡しの窓口（<see cref="ITransferDesk"/>）から出す。
/// </summary>
public sealed record WorkTransferContents(WorkId Work) : TransferContents;

/// <summary>ワークの受け渡しの完了で、相手が知らせてくる中身：受け渡したワークの ID。</summary>
public sealed record WorkTransferred(WorkId Work) : TransferredItems;

/// <summary>装置に加工をリクエストするポート（docs/domain/works.md「装置とのやり取り（ワーク）」）。やり取りの方式は未定（未決事項）。</summary>
public interface IWorkProcessingGateway
{
    /// <summary>装置に、ワークの加工をリクエストする（ワークの ID と、レシピのその工程のデバイスデータの名前を渡す）。装置は、受けるか断るかを返す。</summary>
    Task<ProcessingAnswer> RequestProcessingAsync(DeviceSerialNumber device, WorkId work, DeviceDataName deviceData, CancellationToken cancellationToken);
}

/// <summary>加工のリクエストへの装置の返事。</summary>
public abstract record ProcessingAnswer
{
    private protected ProcessingAnswer()
    {
    }

    /// <summary>受けた。</summary>
    public static ProcessingAnswer Accepted { get; } = new ProcessingAccepted();

    /// <summary>断った（その名前のデバイスデータがない、など）。</summary>
    public static ProcessingAnswer Refused(string reason) => new ProcessingRefused(reason);
}

/// <summary>受けた。</summary>
public sealed record ProcessingAccepted : ProcessingAnswer
{
    internal ProcessingAccepted()
    {
    }
}

/// <summary>断った。</summary>
public sealed record ProcessingRefused : ProcessingAnswer
{
    internal ProcessingRefused(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        Reason = reason;
    }

    /// <summary>装置が返したわけ（空のこともある）。</summary>
    public string Reason { get; }
}

/// <summary>ワークの搬送を頼むときの要求元。この要求元の搬送のイベントだけを扱う（ワークの搬送計画と、ワークの受け渡しが使う）。</summary>
public static class WorkTransportRequests
{
    public const string Requester = "works";
}

/// <summary>
/// 上位の頼みで運ぶ搬送（docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」のスタンダード）。その要求元の搬送も、ワークの受け渡しが扱う。
/// 上位の頼みの搬送では、装置で降ろしたあとの加工のリクエストを出さず（加工のリクエストは上位が出す）、
/// 装置の上のワークは、加工の段階を知らないので、加工中でも積ませる（要確認のワークは積ませない）。
/// </summary>
public sealed record HostDirectedTransports
{
    /// <param name="requester">上位の頼みの搬送を、配車に頼むときの要求元。</param>
    /// <exception cref="ArgumentException">空か、空白だけのとき。ワークの管理の要求元と同じとき。</exception>
    public HostDirectedTransports(string requester)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requester);
        if (requester == WorkTransportRequests.Requester)
        {
            throw new ArgumentException("上位の頼みの搬送の要求元は、ワークの管理の要求元と別にしてください。", nameof(requester));
        }

        Requester = requester;
    }

    public string Requester { get; }
}

/// <summary>ワークの受け渡しの完了を受けた結果。</summary>
public enum WorkTransferReportResult
{
    /// <summary>所在を変え、配車に伝えた。</summary>
    Recorded,

    /// <summary>同じ完了が重なって届いた。もう扱ったので、何もしない。</summary>
    AlreadyReported,

    /// <summary>届いたワークの ID が約束と違ったので、約束したワークを所在不明にし、配車には完了を伝えた（画面で知らせる）。</summary>
    IdMismatched,

    /// <summary>その搬送には、許可を出していない。</summary>
    NotGranted,
}

/// <summary>ワークの受け渡しの窓口（配車の「許可がほしい」を受けて許可を出し、完了を受けて所在を変える）。</summary>
public interface IWorkTransfers
{
    /// <summary>装置かローダーから、ワークの受け渡しの完了が届いた。</summary>
    /// <param name="transferred">受け渡したワークの ID。</param>
    Task<WorkTransferReportResult> ReportTransferCompletedAsync(TransportId transport, WorkId transferred, CancellationToken cancellationToken);

    /// <summary>装置の上で要確認のワークに、加工のリクエストを出し直す（画面から）。受けたら加工中にする。</summary>
    Task<ProcessingRetryResult> RetryProcessingAsync(WorkId work, CancellationToken cancellationToken);
}

/// <summary>加工のリクエストを出し直した結果。</summary>
public enum ProcessingRetryResult
{
    /// <summary>装置が受けた（加工中にした）。</summary>
    Accepted,

    /// <summary>また断られた（要確認のまま）。</summary>
    Refused,

    /// <summary>返事がなかった（要確認のまま）。</summary>
    NoReply,

    /// <summary>そのワークがない。</summary>
    WorkNotFound,

    /// <summary>装置の上で要確認のワークでない。</summary>
    NotNeedsCheck,
}
