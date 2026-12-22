namespace FlowHub.HostLink.Contracts;

/// <summary>
/// 上位システムとの連携の判定を、1か所にまとめた型（docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」と
/// 「インテグレーテッドで上位と通信する（1台の装置として）」）。種類ごとのモードと、ワークのインテグレーテッドで上位とつなぐかから、
/// 「上位と連携しているか」「上位とつないでいるか」「報告を送るか」などを答える。組み立てと画面は、モードを自分で比べずに、これに聞く。
/// </summary>
public sealed record HostLinkProfile
{
    /// <param name="modes">種類ごとのモード。</param>
    /// <param name="integratedWorkLinked">
    /// ワークのインテグレーテッドで、上位とつなぐ設定か。ワークのモードがインテグレーテッドでなければ読まない（つながない扱い。上位とは、搬送の頼みの口でつなぐ）。
    /// </param>
    public HostLinkProfile(HostLinkModes modes, bool integratedWorkLinked)
    {
        ArgumentNullException.ThrowIfNull(modes);
        Modes = modes;
        WorkCellLinked = !IsLinked(modes.Work) && integratedWorkLinked;
    }

    /// <summary>種類ごとのモード。</summary>
    public HostLinkModes Modes { get; }

    /// <summary>ワークのインテグレーテッドで、上位とつないでいるか（このシステムを1台の装置として、上位と通信する。セルとしての窓口）。</summary>
    public bool WorkCellLinked { get; }

    /// <summary>ワークの搬送が上位と連携しているか（スタンダードかコネクテッド。上位の役割の画面と操作は、上位に任せる）。</summary>
    public bool WorkLinked => IsLinked(Modes.Work);

    /// <summary>消耗品の搬送が上位と連携しているか（スタンダードかコネクテッド。上位の役割の画面と操作は、上位に任せる）。</summary>
    public bool ConsumableLinked => IsLinked(Modes.Consumable);

    /// <summary>ワークの搬送がコネクテッドか（装置の知らせを聞いて、先回りと見える化をする）。</summary>
    public bool WorkConnected => IsConnected(Modes.Work);

    /// <summary>ワークのインテグレーテッドで、上位とつながないか（スタンドアロン。入庫の指定は、画面でするしかない）。</summary>
    public bool WorkStandalone => !WorkLinked && !WorkCellLinked;

    /// <summary>
    /// 上位へ報告を送るか（どれかの種類が上位と連携しているか、ワークのインテグレーテッドで上位とつないでいる）。
    /// 送らないなら、上位とはやり取りしない（画面の頭にも、モードを出さない）。
    /// </summary>
    public bool SendsReports => WorkLinked || ConsumableLinked || WorkCellLinked;

    /// <summary>そのモードが、上位と連携しているか（スタンダードかコネクテッド）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値のモードのとき。</exception>
    public static bool IsLinked(HostLinkMode mode) => mode switch
    {
        HostLinkMode.Integrated => false,
        HostLinkMode.Standard or HostLinkMode.Connected => true,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "決めていない値のモードです。"),
    };

    /// <summary>そのモードが、コネクテッドか。</summary>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値のモードのとき。</exception>
    public static bool IsConnected(HostLinkMode mode) => mode switch
    {
        HostLinkMode.Connected => true,
        HostLinkMode.Integrated or HostLinkMode.Standard => false,
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "決めていない値のモードです。"),
    };
}
