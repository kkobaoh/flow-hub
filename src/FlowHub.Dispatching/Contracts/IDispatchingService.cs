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
    /// </summary>
    Task<TransportId> RequestTransportFromAgvAsync(AgvTransportOrder order, CancellationToken cancellationToken);

    /// <summary>割り当て前の搬送を取りやめる。割り当てたあとなら取りやめずに false を返す（そのまま運ぶ）。</summary>
    Task<bool> CancelTransportAsync(TransportId id, CancellationToken cancellationToken);

    /// <summary>
    /// 搬送を取りやめる。割り当てたあとでも、AGV へのコマンドの単位で取りやめ、<see cref="TransportCanceled"/> で知らせる。
    /// </summary>
    Task<TransportCancelResult> CancelAsync(TransportId id, CancellationToken cancellationToken);

    /// <summary>システムの運転状態がスタートか（停止中は、自動で判断して頼みごとをしない）。</summary>
    bool IsRunning { get; }

    /// <summary>受け渡しの相手が、受け渡しを終えた。</summary>
    Task ReportTransferCompletedAsync(TransportId id, CancellationToken cancellationToken);

    /// <summary>
    /// パネルへの経路の距離を見積もる（ステーションの選び方の「装置から近い順」に使う）。公開中のマップのつながりの距離の合計で、一方通行は守る。
    /// 特殊消耗品受け渡しパネルは、そのキャリアを付けた AGV のどれかが走れるときだけ通る（積んだまま止まっている AGV からなら、その AGV が走れるとき）。
    /// </summary>
    /// <param name="carrier">運ぶキャリアの種類。</param>
    Task<TravelDistance> EstimateDistanceAsync(DistanceStart from, PanelId destination, CarrierTypeId carrier, CancellationToken cancellationToken);
}
