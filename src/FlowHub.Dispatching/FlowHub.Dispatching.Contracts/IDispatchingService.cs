using FlowHub.Map.Contracts;
namespace FlowHub.Dispatching.Contracts;

/// <summary>
/// 配車の窓口のうち、消耗品の管理や搬送計画など、ほかのコンテキストから使うもの。
/// </summary>
public interface IDispatchingService
{
    /// <summary>搬送を頼む（1往復ぶん）。</summary>
    Task<TransportId> RequestTransportAsync(TransportOrder order, CancellationToken cancellationToken);

    /// <summary>
    /// AGV 自身を搬送元にした搬送を頼む（ものを積んだまま止まっている AGV に、届けるか返すかさせる）。積み込みを飛ばして、搬送先へ向かう。
    /// その AGV がどこで止まるかがわからなければ、断る（<see cref="AgvTransportRefusal.StopPositionUnknown"/>）。
    /// </summary>
    Task<AgvTransportRequestResult> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken);

    /// <summary>
    /// 割り当て前の搬送を取りやめる。割り当てたあとなら取りやめずに false を返す（そのまま運ぶ）。
    /// 取りやめたら、<see cref="TransportCanceledBeforeAssignment"/> で知らせる。
    /// </summary>
    Task<bool> CancelTransportAsync(TransportId id, CancellationToken cancellationToken);

    /// <summary>
    /// 搬送を取りやめる。割り当て前なら待ち行列から外して <see cref="TransportCanceledBeforeAssignment"/> で知らせる。
    /// 割り当てたあとでも、AGV へのコマンドの単位で取りやめ、<see cref="TransportCanceled"/> で知らせる。
    /// 知らない搬送（忘れた搬送など）なら、<see cref="TransportCancelResult.UnknownTransport"/> を返して捨てる。
    /// </summary>
    Task<TransportCancelResult> CancelAsync(TransportId id, CancellationToken cancellationToken);

    /// <summary>システムの運転状態がスタートか（停止中は、自動で判断して頼みごとをしない）。</summary>
    bool IsRunning { get; }

    /// <summary>その搬送に、受け渡しの許可をいま出してよいか（許可を断った搬送の頼み直しに使う）。知らない搬送なら、受け渡しの段階ではない。</summary>
    TransferReadiness TransferReadinessOf(TransportId id);

    /// <summary>
    /// 受け渡しの相手が、受け渡しを終えた。段階と合わなければ状態を変えずに知らせ、知らない搬送（忘れた搬送など）なら捨てる（結果で返す）。
    /// </summary>
    Task<TransferCompletionResult> ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken);

    /// <summary>
    /// パネルへの経路の距離を見積もる（ステーションの選び方の「装置から近い順」に使う）。公開中のマップのつながりの距離の合計で、一方通行は守る。
    /// 特殊消耗品受け渡しパネルは、そのキャリアを付けた AGV のどれかが走れるときだけ通る（積んだまま止まっている AGV からなら、その AGV が走れるとき）。
    /// </summary>
    /// <param name="from">測り始めるところ（パネルからなら、運ぶキャリアの種類も持つ）。</param>
    Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CancellationToken cancellationToken);
}
