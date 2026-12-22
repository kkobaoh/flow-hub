using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Contracts;

/// <summary>
/// 割り当て済みの搬送の段階（画面に出すため）。
/// </summary>
public enum AssignedTransportStage
{
    MovingToSource,
    LoweringAtSource,
    TransferringAtSource,
    RaisingAtSource,
    MovingToDestination,
    LoweringAtDestination,
    TransferringAtDestination,
    RaisingAtDestination,

    /// <summary>AGV が異常になったため中断した（位置リセットのあとに、やり直すか取りやめるかを選ぶ）。</summary>
    Interrupted,

    /// <summary>受け渡しの途中で中断した（やり直せず、取りやめるだけ）。</summary>
    InterruptedDuringTransfer,

    /// <summary>中断した搬送をやり直す前に、下がっていたキャリアを上げている。</summary>
    RaisingForRetry,
}

/// <summary>搬送元。受け渡しをする場所か、ものを積んだまま止まっている AGV 自身。</summary>
public abstract record AssignmentSource;

/// <summary>搬送元が、受け渡しをする場所。</summary>
/// <param name="Panel">受け渡しパネル。</param>
/// <param name="Endpoint">受け渡しの相手（装置やステーション）の参照。配車にとっては中身のわからない値。</param>
public sealed record SourceTransferPoint(PanelId Panel, string Endpoint) : AssignmentSource;

/// <summary>搬送元が、ものを積んだまま止まっている AGV 自身。</summary>
public sealed record SourceAgv(AgvSerialNumber Agv) : AssignmentSource;

/// <summary>
/// AGV に割り当てている搬送（画面に出すため）。
/// </summary>
/// <param name="DestinationEndpoint">搬送先の受け渡しの相手の参照。配車にとっては中身のわからない値。</param>
/// <param name="Paused">一時停止しているか（運転状態の停止、AGV の緊急停止など）。</param>
public sealed record AgvAssignment(
    AgvSerialNumber Agv,
    TransportId Transport,
    AssignmentSource Source,
    PanelId DestinationPanel,
    string DestinationEndpoint,
    AssignedTransportStage Stage,
    bool Paused);

/// <summary>
/// 搬送の一覧の1件（画面に出すため）。待ち行列にあるものと、AGV に割り当てているもの（中断したものも含む）。
/// </summary>
/// <param name="Requester">頼んだ側。</param>
/// <param name="CargoRefs">運ぶものの参照。配車にとっては中身のわからない値。</param>
/// <param name="DestinationEndpoint">搬送先の受け渡しの相手の参照。</param>
/// <param name="NeededBy">必要時刻。</param>
/// <param name="Progress">割り当て待ちか、割り当てた AGV と段階か。</param>
public sealed record TransportListing(
    TransportId Transport,
    string Requester,
    IReadOnlyList<string> CargoRefs,
    AssignmentSource Source,
    PanelId DestinationPanel,
    string DestinationEndpoint,
    DateTimeOffset NeededBy,
    TransportProgress Progress)
{
    public bool Equals(TransportListing? other) =>
        other is not null
        && Transport == other.Transport
        && Requester == other.Requester
        && CargoRefs.SequenceEqual(other.CargoRefs)
        && Source == other.Source
        && DestinationPanel == other.DestinationPanel
        && DestinationEndpoint == other.DestinationEndpoint
        && NeededBy == other.NeededBy
        && Progress == other.Progress;

    public override int GetHashCode() => HashCode.Combine(Transport, NeededBy, Progress);
}

/// <summary>AGV を、配車が動かす AGV から外した結果。</summary>
public enum AgvRemovalResult
{
    Unregistered,

    /// <summary>搬送を割り当てている（外していない）。</summary>
    HasTransport,

    /// <summary>取りやめで、ものを積んだまま止まっている（外していない）。</summary>
    Loaded,

    /// <summary>登録されていない。</summary>
    NotFound,
}

/// <summary>搬送の進み具合。</summary>
public abstract record TransportProgress;

/// <summary>待ち行列で、AGV の割り当てを待っている。</summary>
public sealed record WaitingForAgv : TransportProgress
{
    /// <summary>搬送元か搬送先の受け渡しパネルが混んでいる（もう上限の台数の AGV が向かっている）ので、割り当てずに待たせているか。</summary>
    public bool PanelCrowded { get; init; }
}

/// <summary>AGV に割り当てている。</summary>
/// <param name="Paused">一時停止しているか（運転状態の停止、AGV の緊急停止など）。</param>
public sealed record AssignedTo(AgvSerialNumber Agv, AssignedTransportStage Stage, bool Paused) : TransportProgress;

/// <summary>受け渡しの許可を、いま出してよいか（許可を断った搬送の頼み直しに使う。docs/domain/consumables.md「許可を断ったあとの頼み直し」）。</summary>
public enum TransferReadiness
{
    /// <summary>出してよい（運転状態がスタートで、搬送は受け渡し待ち。一時停止も中断もしていない）。</summary>
    Ready,

    /// <summary>運転状態が停止なので、出さない（停止中は受け渡しの許可を出さない）。</summary>
    SystemStopped,

    /// <summary>搬送が一時停止している（AGV が緊急停止で止まった）ので、出さない。</summary>
    Paused,

    /// <summary>搬送が中断した（AGV が異常、経路がない）ので、出さない。</summary>
    Interrupted,

    /// <summary>受け渡しの段階の搬送ではない（取りやめた、終わった、まだ受け渡しパネルに着いていない）。</summary>
    NotTransferring,
}

/// <summary>受け渡しの許可を、いま出してよいかの決まり（配車と画面で同じ決まりを使う）。</summary>
public static class TransferReadinessRule
{
    /// <param name="running">運転状態がスタートか。</param>
    /// <param name="progress">搬送の進み具合。</param>
    public static TransferReadiness Of(bool running, TransportProgress progress)
    {
        ArgumentNullException.ThrowIfNull(progress);
        return progress switch
        {
            AssignedTo { Stage: AssignedTransportStage.Interrupted or AssignedTransportStage.InterruptedDuringTransfer } => TransferReadiness.Interrupted,
            AssignedTo { Stage: AssignedTransportStage.TransferringAtSource or AssignedTransportStage.TransferringAtDestination } assigned =>
                !running ? TransferReadiness.SystemStopped : assigned.Paused ? TransferReadiness.Paused : TransferReadiness.Ready,
            AssignedTo or WaitingForAgv => TransferReadiness.NotTransferring,
            _ => throw new ArgumentOutOfRangeException(nameof(progress), progress, "知らない搬送の進み具合です。"),
        };
    }
}
