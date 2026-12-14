namespace FlowHub.HostLink.Contracts;

/// <summary>
/// 上位システムとの連携のモード（docs/domain.md「上位システムとの連携のモード（MCS とスタンドアロン）」）。
/// ワークの搬送と消耗品の搬送で、別々に選ぶ（<see cref="HostLinkModes"/>）。
/// </summary>
public enum HostLinkMode
{
    /// <summary>連携しない：このシステムが決める（ワークはレシピ・運ぶ先・加工のリクエスト・入庫の指定、消耗品は自動供給）。</summary>
    NotLinked,

    /// <summary>段階1（基本的な MCS）：上位の頼みで運ぶ。</summary>
    Stage1,

    /// <summary>段階2：段階1に、見える化と効率化を加える。</summary>
    Stage2,
}

/// <summary>
/// 種類ごと（ワークの搬送、消耗品の搬送）の、上位システムとの連携のモード。2つは独立で、どの組み合わせも選べる。
/// </summary>
public sealed record HostLinkModes
{
    /// <param name="work">ワークの搬送のモード。</param>
    /// <param name="consumable">消耗品の搬送のモード。</param>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値のモードのとき。</exception>
    public HostLinkModes(HostLinkMode work, HostLinkMode consumable)
    {
        Work = Defined(work, nameof(work));
        Consumable = Defined(consumable, nameof(consumable));
    }

    /// <summary>ワークの搬送のモード。</summary>
    public HostLinkMode Work { get; }

    /// <summary>消耗品の搬送のモード。</summary>
    public HostLinkMode Consumable { get; }

    private static HostLinkMode Defined(HostLinkMode mode, string name) =>
        Enum.IsDefined(mode) ? mode : throw new ArgumentOutOfRangeException(name, mode, "上位システムとの連携のモードは、連携しない・段階1・段階2 のどれかにしてください。");
}
