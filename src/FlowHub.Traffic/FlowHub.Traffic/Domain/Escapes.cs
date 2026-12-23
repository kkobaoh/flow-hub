using System.Globalization;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>逃がす先の待機パネルと、そこまでの移動コスト（そこまでのパネルをすべて予約できるものだけ）。</summary>
internal sealed record EscapeOption(PanelId Standby, TimeSpan Cost);

/// <summary>待ちの輪の中の AGV と、その AGV を逃がせる待機パネル。</summary>
/// <param name="NeededBy">搬送の必要時刻。搬送のない移動なら null。</param>
internal sealed record EscapeCandidate(AgvSerialNumber Agv, DateTimeOffset? NeededBy, IReadOnlyList<EscapeOption> Options)
{
    /// <summary>今の行き先のあいだに、もう逃がした回数。</summary>
    public int Escapes { get; init; }
}

/// <summary>待ちの輪を解くために、逃がすかどうかの判断。</summary>
internal abstract record EscapeDecision;

/// <summary>この AGV を、この待機パネルへ逃がす。</summary>
/// <param name="Reason">選んだ理由（ログと画面に出す）。</param>
internal sealed record Escape(AgvSerialNumber Agv, PanelId Standby, string Reason) : EscapeDecision;

/// <summary>どの AGV も逃がせない（逃がす先までの予約が取れないか、上限まで逃がした）。</summary>
internal sealed record NoEscape : EscapeDecision;

/// <summary>
/// 待ちの輪を解くために逃がす AGV と待機パネルを選ぶ（docs/domain/traffic.md「保険：デッドロックを検出して解消する」）。
/// </summary>
internal static class Escapes
{
    /// <summary>同じ行き先のあいだに、1台を逃がす回数の上限。逃がしても戻るとまた輪になることを、終わりなく繰り返さないため（2026-12-22 に決定）。</summary>
    public const int MaxEscapes = 3;

    /// <summary>
    /// 搬送のない AGV を先に、搬送中どうしなら必要時刻が一番遅い AGV を、同じなら ID の順に選ぶ。逃がす先のない AGV と、上限まで逃がした AGV は飛ばす。
    /// 逃がす先は、移動コストが一番小さい待機パネル（同じならパネルの ID の順）。
    /// </summary>
    public static EscapeDecision Choose(IEnumerable<EscapeCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var chosen = candidates
            .Where(c => c.Options.Count > 0 && c.Escapes < MaxEscapes)
            .OrderBy(c => c.NeededBy is not null)
            .ThenByDescending(c => c.NeededBy)
            .ThenBy(c => c.Agv.Value, StringComparer.Ordinal)
            .FirstOrDefault();
        if (chosen is null)
        {
            return new NoEscape();
        }

        var standby = chosen.Options
            .OrderBy(o => o.Cost)
            .ThenBy(o => o.Standby.Value, StringComparer.Ordinal)
            .First();
        var who = chosen.NeededBy is { } neededBy
            ? $"搬送のない AGV がいないので、搬送の必要時刻（{neededBy.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}）が一番遅い AGV を選びました"
            : "搬送のない AGV を選びました";
        var where = $"逃がす先は、移動コスト（{standby.Cost.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture)}秒）が一番小さい空きの待機パネル {standby.Standby} です";
        return new Escape(chosen.Agv, standby.Standby, $"{who}。{where}。");
    }
}
