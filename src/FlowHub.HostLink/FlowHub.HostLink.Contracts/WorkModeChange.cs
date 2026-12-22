namespace FlowHub.HostLink.Contracts;

/// <summary>
/// ワークの搬送のモードの印。前の起動のときの印と比べて、モードを変えて再起動したかを決める（docs/domain/host-link.md「モードを変えたとき」）。
/// インテグレーテッドでは、上位とつなぐか（<c>HostLink:WorkHost</c>）も含める（入庫の前の指定の覚えが変わるため）。
/// </summary>
public sealed record WorkModeMark
{
    private const string StandardCode = "standard";
    private const string ConnectedCode = "connected";
    private const string IntegratedCode = "integrated";
    private const string IntegratedLinkedCode = "integrated-linked";

    private WorkModeMark(HostLinkMode work, bool integratedLinked)
    {
        Work = work;
        IntegratedLinked = integratedLinked;
    }

    /// <summary>ワークの搬送のモード。</summary>
    public HostLinkMode Work { get; }

    /// <summary>インテグレーテッドで、上位とつなぐか（スタンダードとコネクテッドでは、いつも false）。</summary>
    public bool IntegratedLinked { get; }

    /// <param name="work">ワークの搬送のモード。</param>
    /// <param name="integratedLinked">インテグレーテッドで上位とつなぐか（スタンダードとコネクテッドでは見ない）。</param>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値のモードのとき。</exception>
    public static WorkModeMark Of(HostLinkMode work, bool integratedLinked) => work switch
    {
        HostLinkMode.Integrated => new WorkModeMark(work, integratedLinked),
        HostLinkMode.Standard or HostLinkMode.Connected => new WorkModeMark(work, integratedLinked: false),
        _ => throw new ArgumentOutOfRangeException(nameof(work), work, "決めていない値のモードです。"),
    };

    /// <summary>DB に残す形。</summary>
    internal string Code => (Work, IntegratedLinked) switch
    {
        (HostLinkMode.Standard, _) => StandardCode,
        (HostLinkMode.Connected, _) => ConnectedCode,
        (HostLinkMode.Integrated, false) => IntegratedCode,
        (HostLinkMode.Integrated, true) => IntegratedLinkedCode,
        _ => throw new InvalidOperationException($"決めていない値のモードです（{Work}）。"),
    };

    /// <summary>DB に残した形から戻す。読めない形なら、印がないのと同じ（<see langword="false"/>）。</summary>
    internal static bool TryParse(string code, out WorkModeMark mark)
    {
        WorkModeMark? parsed = code switch
        {
            StandardCode => Of(HostLinkMode.Standard, integratedLinked: false),
            ConnectedCode => Of(HostLinkMode.Connected, integratedLinked: false),
            IntegratedCode => Of(HostLinkMode.Integrated, integratedLinked: false),
            IntegratedLinkedCode => Of(HostLinkMode.Integrated, integratedLinked: true),
            _ => null,
        };
        mark = parsed ?? Of(HostLinkMode.Integrated, integratedLinked: false);
        return parsed is not null;
    }
}

/// <summary>
/// 起動のときに、前の起動のモードの印と比べた結果（docs/domain/host-link.md「モードを変えたとき」）。
/// </summary>
public abstract record WorkModeChange
{
    private WorkModeChange()
    {
    }

    /// <summary>同じモードのまま再起動した（覚えは、今までどおり DB から戻す）。</summary>
    public sealed record Same : WorkModeChange;

    /// <summary>
    /// 前の起動のモードの印がない（初めての起動か、印を残す前の DB）。どのモードの覚えかわからないので、残っていた覚えは捨てた（基本の原則2）。
    /// </summary>
    /// <param name="ForgottenSignals">捨てた知らせの覚えの数（知らせを受けた装置とローダー、加工が終わったワーク、「受け入れできる」）。</param>
    /// <param name="ForgottenDesignations">捨てた、まだ当てていない入庫の前の指定の数。</param>
    public sealed record Unrecorded(int ForgottenSignals, int ForgottenDesignations) : WorkModeChange;

    /// <summary>モードを変えて再起動したので、前のモードの覚えを捨てた。</summary>
    /// <param name="Previous">前の起動のモード。</param>
    /// <param name="ForgottenSignals">捨てた知らせの覚えの数（知らせを受けた装置とローダー、加工が終わったワーク、「受け入れできる」）。</param>
    /// <param name="ForgottenDesignations">捨てた、まだ当てていない入庫の前の指定の数。</param>
    public sealed record Changed(WorkModeMark Previous, int ForgottenSignals, int ForgottenDesignations) : WorkModeChange;
}
