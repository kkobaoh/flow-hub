using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>
/// サーバーを再起動しても戻す、1台の走行の写し（docs/domain.md「外部とのやり取りと、再起動の決まり」。2026-12-10 に決定。D1）。
/// AGV の位置、パネルの予約、渡した区間と、渡した区間の完了の通知を見分けるのに要る覚え（直前に受け付けた完了、位置リセットで捨てた番号）。
/// まだ渡していない区間、行き先、待っているコマンド（緊急停止、アラームクリア、位置リセット、キャリア）は残さない。
/// </summary>
/// <param name="Position">今の位置。わからなければ null。</param>
/// <param name="Reserved">予約しているパネル（ID の順）。</param>
/// <param name="Active">渡した区間（走り終えていなければ）。なければ null。</param>
/// <param name="StaleBelow">これより小さい番号の動作コマンドは、位置リセットで捨てたもの。</param>
/// <param name="LastAccepted">直前に受け付けた完了の通知。なければ null。</param>
internal sealed record AgvTravelState(
    Pose? Position,
    IReadOnlyList<PanelId> Reserved,
    ActiveSectionState? Active,
    long StaleBelow,
    CompletedStep? LastAccepted)
{
    /// <summary>何も覚えていない（位置がわからない）。</summary>
    public static AgvTravelState Empty { get; } = new(null, [], null, 0, null);

    public bool Equals(AgvTravelState? other) =>
        other is not null && Position == other.Position && Reserved.SequenceEqual(other.Reserved) && Active == other.Active
        && StaleBelow == other.StaleBelow && LastAccepted == other.LastAccepted;

    public override int GetHashCode() => HashCode.Combine(Position, Reserved.Count, Active, StaleBelow, LastAccepted);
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
internal sealed record CompletedStep(long Number, MoveDirection? Direction, PanelId? Arrived);
