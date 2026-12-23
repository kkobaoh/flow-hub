using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>
/// サーバーを再起動しても戻す、1台の走行の写し（docs/domain/system.md「外部とのやり取りと、再起動の決まり」。2026-12-10 に決定。D1。2026-12-11 に足した。C7）。
/// AGV の位置、パネルの予約、渡した区間と、渡した区間の完了の通知を見分けるのに要る覚え（直前に受け付けた完了、位置リセットで捨てた番号）。
/// AGV の状態（異常、緊急停止中、位置リセット待ちの段階と、待っているアラームクリア・位置リセットの番号）、キャリアの状態、待っているコマンドも残す。
/// まだ渡していない区間と、行き先は残さない（配車の搬送は、再起動で取りやめた扱い）。
/// </summary>
/// <param name="Position">今の位置。わからなければ null。</param>
/// <param name="Reserved">予約しているパネル（ID の順）。</param>
/// <param name="Active">渡した区間（走り終えていなければ）。なければ null。</param>
/// <param name="StaleBelow">これより小さい番号の動作コマンドは、位置リセットで捨てたもの。</param>
/// <param name="LastAccepted">直前に受け付けた完了の通知。なければ null。</param>
/// <param name="Stage">止まっているか（緊急停止中、異常）と、完了を待っているアラームクリア・位置リセット。</param>
/// <param name="Carrier">キャリアの状態と、完了を待っている・渡し直すキャリアのコマンド。</param>
/// <param name="Pending">待っているコマンド（まだ渡していないもの、渡したが受け取りを確かめていないもの。用意した順）。</param>
/// <param name="PendingControl">切り離しから戻す位置リセットを待っているときの、戻す先（<see cref="AgvOperation.PendingControl"/>）。待っていなければ null。走行（<see cref="AgvTravel"/>）は持たず、<see cref="AgvOperation.Snapshot"/> が足す（2026-12-11 に決定）。</param>
internal sealed record AgvTravelState(
    Pose? Position,
    IReadOnlyList<PanelId> Reserved,
    ActiveSectionState? Active,
    long StaleBelow,
    CompletedStep? LastAccepted,
    TravelStageState Stage,
    CarrierMemory Carrier,
    IReadOnlyList<PendingCommand> Pending,
    ControlStatus? PendingControl = null)
{
    /// <summary>何も覚えていない（位置がわからない）。</summary>
    public static AgvTravelState Empty { get; } = new(null, [], null, 0, null, TravelStageState.Running, CarrierMemory.Raised, []);

    public bool Equals(AgvTravelState? other) =>
        other is not null && Position == other.Position && Reserved.SequenceEqual(other.Reserved) && Active == other.Active
        && StaleBelow == other.StaleBelow && LastAccepted == other.LastAccepted
        && Stage == other.Stage && Carrier == other.Carrier && Pending.SequenceEqual(other.Pending) && PendingControl == other.PendingControl;

    public override int GetHashCode() => HashCode.Combine(HashCode.Combine(Position, Reserved.Count, Active, StaleBelow, LastAccepted, Stage, Carrier, Pending.Count), PendingControl);
}

/// <summary>渡した区間（AGV に渡した動作コマンド）と、まだ完了の通知を受けていない動作。</summary>
internal sealed record ActiveSectionState(long Number, TravelSection Section, IReadOnlyList<TravelCommand> Remaining)
{
    public bool Equals(ActiveSectionState? other) =>
        other is not null && Number == other.Number && SectionEquals(Section, other.Section) && Remaining.SequenceEqual(other.Remaining);

    public override int GetHashCode() => HashCode.Combine(Number, Remaining.Count);

    private static bool SectionEquals(TravelSection a, TravelSection b) =>
        ReferenceEquals(a, b) || (a.Commands.SequenceEqual(b.Commands) && a.Panels.SequenceEqual(b.Panels) && a.End == b.End);
}

/// <summary>受け付けた1つの動作の完了の通知。前進・後退なら向きと着いたパネル、回転なら両方 null。</summary>
internal sealed record CompletedStep(long Number, MoveDirection? Direction, PanelId? Arrived)
{
    /// <summary>その動作の完了の通知とみなせるか。</summary>
    public bool Matches(TravelCommand step) => step switch
    {
        ForwardCommand forward => Direction == MoveDirection.Forward && Arrived == forward.To,
        BackwardCommand backward => Direction == MoveDirection.Backward && Arrived == backward.To,
        TurnCommand => Direction is null,
        _ => throw new InvalidOperationException($"想定していない走行のコマンドです：{step}"),
    };
}

/// <summary>止まっているか。</summary>
internal enum TravelHalt
{
    /// <summary>止まっていない。</summary>
    None,

    /// <summary>緊急停止中（アラームクリアで続きを走れる）。</summary>
    EmergencyStopped,

    /// <summary>異常（位置リセットが要る）。</summary>
    Error,
}

/// <summary>止まっているかと、完了を待っているアラームクリア・位置リセットの番号（待っていなければ null）。</summary>
internal sealed record TravelStageState(TravelHalt Halt, long? AwaitingAlarmClear, long? AwaitingPositionReset)
{
    /// <summary>止まっておらず、何も待っていない。</summary>
    public static TravelStageState Running { get; } = new(TravelHalt.None, null, null);
}

/// <summary>キャリアの状態と、完了を待っているキャリアのコマンド、アラームクリアのあとに渡し直すキャリアのコマンド（なければ null）。</summary>
internal sealed record CarrierMemory(CarrierState State, AgvCommand? InFlight, AgvCommand? ToReissue)
{
    /// <summary>上がっていて、何も待っていない。</summary>
    public static CarrierMemory Raised { get; } = new(CarrierState.Raised, null, null);
}

/// <summary>
/// 待っているコマンド（AGV に渡すために用意したもの）。
/// </summary>
/// <param name="Command">コマンド。</param>
/// <param name="HandedOut">レスポンスで AGV に渡したか（受け取ったかどうかは、次の GET でわかる）。</param>
/// <param name="WithdrawIfNotReceived">次の GET で受け取っていなかったとわかったら取り下げるか。</param>
/// <param name="ReissueOnWithdraw">取り下げたとき、アラームクリアのあとに渡し直すか。</param>
/// <param name="ReleaseOnWithdraw">取り下げたとき、使わなくなったパネルの予約を外すか。</param>
internal sealed record PendingCommand(AgvCommand Command, bool HandedOut, bool WithdrawIfNotReceived, bool ReissueOnWithdraw, bool ReleaseOnWithdraw);
