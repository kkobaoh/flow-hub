using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>搬送の段階の性質。</summary>
/// <param name="Shown">画面に出す、割り当て済みの段階（割り当て前と、終わった段階は null）。中断は、受け渡しの途中かで分ける（<see cref="TransportStages.AssignedStageOf"/>）。</param>
/// <param name="IsMoving">AGV を動かしている段階（止める先へ動かせる。取りやめたら止める）。</param>
/// <param name="IsCarrier">キャリアの上げ下げの段階（コマンドを出したあとに中断したら、積んだか降ろしたかわからない）。</param>
/// <param name="IsTransferring">受け渡しの許可を頼み、完了を待つ段階。</param>
/// <param name="IsBoundForSource">搬送元へ向かっているか、搬送元で受け渡し中（積み終えてキャリアを上げるまで）。</param>
/// <param name="IsBoundForDestination">これから搬送先へ行くか、搬送先で受け渡し中（割り当ててから、降ろし終えてキャリアを上げるまで）。</param>
internal sealed record TransportStageTraits(AssignedTransportStage? Shown, bool IsMoving, bool IsCarrier, bool IsTransferring, bool IsBoundForSource = false, bool IsBoundForDestination = false);

/// <summary>
/// 搬送の段階ごとの性質の表（R7。2026-12-21）。段階を足すときは、<see cref="TransportStage"/> とこの表と、画面に出すなら
/// <see cref="AssignedTransportStage"/> を直す（表にない段階は、テストで見つける）。
/// </summary>
internal static class TransportStages
{
    private static readonly Dictionary<TransportStage, TransportStageTraits> Table = new()
    {
        [TransportStage.Waiting] = new(null, IsMoving: false, IsCarrier: false, IsTransferring: false),
        [TransportStage.MovingToSource] = new(AssignedTransportStage.MovingToSource, IsMoving: true, IsCarrier: false, IsTransferring: false, IsBoundForSource: true, IsBoundForDestination: true),
        [TransportStage.LoweringAtSource] = new(AssignedTransportStage.LoweringAtSource, IsMoving: false, IsCarrier: true, IsTransferring: false, IsBoundForSource: true, IsBoundForDestination: true),
        [TransportStage.TransferringAtSource] = new(AssignedTransportStage.TransferringAtSource, IsMoving: false, IsCarrier: false, IsTransferring: true, IsBoundForSource: true, IsBoundForDestination: true),
        [TransportStage.RaisingAtSource] = new(AssignedTransportStage.RaisingAtSource, IsMoving: false, IsCarrier: true, IsTransferring: false, IsBoundForSource: true, IsBoundForDestination: true),
        [TransportStage.MovingToDestination] = new(AssignedTransportStage.MovingToDestination, IsMoving: true, IsCarrier: false, IsTransferring: false, IsBoundForDestination: true),
        [TransportStage.LoweringAtDestination] = new(AssignedTransportStage.LoweringAtDestination, IsMoving: false, IsCarrier: true, IsTransferring: false, IsBoundForDestination: true),
        [TransportStage.TransferringAtDestination] = new(AssignedTransportStage.TransferringAtDestination, IsMoving: false, IsCarrier: false, IsTransferring: true, IsBoundForDestination: true),
        [TransportStage.RaisingAtDestination] = new(AssignedTransportStage.RaisingAtDestination, IsMoving: false, IsCarrier: true, IsTransferring: false, IsBoundForDestination: true),
        [TransportStage.Completed] = new(null, IsMoving: false, IsCarrier: false, IsTransferring: false),
        [TransportStage.Interrupted] = new(AssignedTransportStage.Interrupted, IsMoving: false, IsCarrier: false, IsTransferring: false),
        [TransportStage.RaisingForRetry] = new(AssignedTransportStage.RaisingForRetry, IsMoving: false, IsCarrier: true, IsTransferring: false),
        [TransportStage.Canceled] = new(null, IsMoving: false, IsCarrier: false, IsTransferring: false),
    };

    /// <summary>表にあるすべての段階。</summary>
    public static IReadOnlyCollection<TransportStage> All => Table.Keys;

    /// <summary>その段階の性質。</summary>
    /// <exception cref="ArgumentOutOfRangeException">表にない段階のとき。</exception>
    public static TransportStageTraits Of(TransportStage stage) =>
        Table.TryGetValue(stage, out var traits) ? traits : throw new ArgumentOutOfRangeException(nameof(stage), stage, "段階の表にない段階です。");

    /// <summary>画面に出す、割り当て済みの段階。受け渡しの途中で中断していれば、そう出す。</summary>
    /// <exception cref="InvalidOperationException">割り当て済みの段階でないとき。</exception>
    public static AssignedTransportStage AssignedStageOf(TransportStage stage, bool interruptedDuringTransfer) =>
        stage == TransportStage.Interrupted && interruptedDuringTransfer
            ? AssignedTransportStage.InterruptedDuringTransfer
            : Of(stage).Shown ?? throw new InvalidOperationException($"割り当て済みの段階ではありません（{stage}）。");
}
