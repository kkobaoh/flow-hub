namespace FlowHub.HostLink.Contracts;

/// <summary>
/// 上位システムとの連携のモード（docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」）。
/// ワークの搬送と消耗品の搬送で、別々に選ぶ（<see cref="HostLinkModes"/>）。
/// </summary>
public enum HostLinkMode
{
    /// <summary>
    /// インテグレーテッド（既定）：このシステムを1つの大きな装置に見立て、中の搬送と加工装置とのやり取りを、このシステムが決める
    /// （ワークはレシピ・運ぶ先・加工のリクエスト・入庫の指定、消耗品は自動供給）。上位がなければ、スタンドアロンでも動く。
    /// 上位と「大きな装置」として通信する口は、まだない（今は、上位の搬送の頼みを受けずに、スタンドアロンとして動く）。
    /// </summary>
    Integrated,

    /// <summary>スタンダード（標準的な MCS）：上位の頼みで運ぶ。このシステムは、運ぶ・受け渡す・所在を持つ。</summary>
    Standard,

    /// <summary>コネクテッド：決めるのは上位のまま、スタンダードに、加工装置の知らせを聞いての効率化（先回り、積まずに待つ）と見える化を加える。</summary>
    Connected,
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
        Enum.IsDefined(mode) ? mode : throw new ArgumentOutOfRangeException(name, mode, "上位システムとの連携のモードは、スタンダード・コネクテッド・インテグレーテッド のどれかにしてください。");
}
