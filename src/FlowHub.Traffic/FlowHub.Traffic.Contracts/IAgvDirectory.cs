namespace FlowHub.Traffic.Contracts;

/// <summary>
/// 登録している AGV の今の様子を読む口（読むだけ。AGV を動かす窓口は <see cref="ITrafficService"/>）。
/// 上位との連携が、上位の「AGV の一覧」の問い合わせに答えるのに使う（docs/domain/host-link.md「上位への報告」）。
/// </summary>
public interface IAgvDirectory
{
    /// <summary>登録しているすべての AGV の今の様子（ID の順）。同じ時点の様子をそろえて読む。</summary>
    IReadOnlyList<AgvView> ListAgvs();
}
