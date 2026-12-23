using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Equipment.Application;

/// <summary>
/// 受け渡しの窓口（通信の口）。受け渡しの相手へ許可を出し、完了を受けて、許可を出した要求元へイベントで届ける（2026-12-09 に決定。作業計画の WK-6）。
/// 何を許可するかの判断と、完了で所在を変えることは、使う側（消耗品の管理、ワークの管理）が受け持つ。
/// </summary>
/// <remarks>
/// 出した許可は、搬送と向き（積む、降ろす）の組ごとにメモリーにだけ持つ（積んだ搬送は再起動で残らないので、使う側が起動のときに扱う）。
/// 相手との通信と、イベントの公開は、ロックの外で行う。
/// </remarks>
public sealed class TransferDesk : ITransferDesk, IDisposable
{
    private readonly ITransferGateway _gateway;
    private readonly IEventPublisher _publisher;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>出した許可と、許可を出した要求元（搬送と向きごと。出した順）。完了が届かないまま搬送が終わることがあるので、古いものから忘れる。</summary>
    private readonly OrderedDictionary<(TransportId Transport, TransferSide Side), (string Requester, TransferPartner Partner)> _granted = [];

    /// <summary>
    /// 完了を届けた受け渡しと、届けた要求元と相手（届けた順。同じ完了がもう一度届いたら、届け直す。届け先が重なりを捨てる。2026-12-11 に決定）。
    /// </summary>
    private readonly OrderedDictionary<(TransportId Transport, TransferSide Side), (string Requester, TransferPartner Partner)> _reported = [];

    /// <summary>
    /// 完了がまだ届いていない許可を覚えておく件数（既定 1000 件）。これより古いものは忘れる
    /// （忘れた受け渡しの完了が届いたら、許可していない完了と同じに扱う）。
    /// </summary>
    internal int GrantedKept { get; init; } = 1000;

    /// <summary>
    /// 完了を届けた受け渡しを覚えておく件数（既定 1000 件）。これより古いものは忘れる
    /// （忘れた受け渡しの完了がまた届いたら、許可していない完了と同じに扱う）。
    /// </summary>
    internal int ReportedKept { get; init; } = 1000;

    /// <param name="gateway">受け渡しの相手に、許可を出すポート。</param>
    /// <param name="publisher">完了を、許可を出した要求元へ届ける（<see cref="TransferReported"/>）。</param>
    public TransferDesk(ITransferGateway gateway, IEventPublisher publisher, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(gateway);
        ArgumentNullException.ThrowIfNull(publisher);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _gateway = gateway;
        _publisher = publisher;
        _timeProvider = timeProvider;
    }

    public void Dispose() => _gate.Dispose();

    public async Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requester);
        ArgumentNullException.ThrowIfNull(partner);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(contents);
        if (!Enum.IsDefined(side))
        {
            throw new ArgumentOutOfRangeException(nameof(side), side, "知らない受け渡しの向きです。");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 覚えてから送る（送れなくても、届いたかわからないので残す。完了が届けば、そのまま届ける）
            Remember(_granted, (transport, side), (requester, partner), GrantedKept);
            _reported.Remove((transport, side));
        }
        finally
        {
            _gate.Release();
        }

        await _gateway.GrantTransferAsync(partner, transport, side, contents, cancellationToken).ConfigureAwait(false);
    }

    public async Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(transferred);
        (string Requester, TransferPartner Partner) granted;
        TransferReportResult result;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_granted.Remove((transport, side), out granted))
            {
                result = TransferReportResult.Delivered;
                Remember(_reported, (transport, side), granted, ReportedKept);
            }
            else if (_reported.TryGetValue((transport, side), out var reported))
            {
                granted = reported;
                result = TransferReportResult.Redelivered; // 同じ完了がもう一度届いた。届け先へ届け直す
            }
            else
            {
                return TransferReportResult.NotGranted;
            }
        }
        finally
        {
            _gate.Release();
        }

        await _publisher.PublishAsync(
            new TransferReported(EventMetadata.CreateRoot(CorrelationIds.Of("transport", transport), _timeProvider), transport, granted.Requester, granted.Partner, side, transferred),
            CancellationToken.None).ConfigureAwait(false);
        return result;
    }

    /// <summary>いちばん新しいものとして覚え（もうあれば、一番あとに移す）、決めた件数を超えたら、古いものから忘れる。</summary>
    private static void Remember<TKey, TValue>(OrderedDictionary<TKey, TValue> remembered, TKey key, TValue value, int kept)
        where TKey : notnull
    {
        remembered.Remove(key);
        remembered.Add(key, value);
        while (remembered.Count > kept)
        {
            remembered.RemoveAt(0);
        }
    }

    /// <summary>搬送を取りやめた。その搬送に出した許可を忘れる（あとから完了が届いても、届けない）。</summary>
    internal async Task OnTransportCanceledAsync(TransportCanceled canceled, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(canceled);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _granted.Remove((canceled.Transport, TransferSide.Load));
            _granted.Remove((canceled.Transport, TransferSide.Unload));
        }
        finally
        {
            _gate.Release();
        }
    }
}
