namespace FlowHub.Gateway.HostSystem;

/// <summary>
/// 上位との連携の窓口を、上位からの HTTP の窓口へ渡す形（ワーク、セル、消耗品のどれも同じ形）。上位とつないでいなければ、その窓口は「連携していない」と断る。
/// </summary>
/// <typeparam name="TLink">頼みと問い合わせを渡す窓口（上位との連携の公開の形）。</typeparam>
public abstract record HostWindow<TLink>
    where TLink : class
{
    private HostWindow()
    {
    }

    /// <summary>上位とつないでいるか。</summary>
    internal bool IsLinked => this is LinkedWindow;

    /// <summary>窓口（つないでいなければ、手前のフィルターで断っているので、ここには来ない）。</summary>
    internal TLink Link => this is LinkedWindow { Target: var link } ? link : throw new InvalidOperationException($"上位とつないでいません（{typeof(TLink).Name}）。");

    internal sealed record NotLinkedWindow : HostWindow<TLink>;

    internal sealed record LinkedWindow(TLink Target) : HostWindow<TLink>;
}

/// <summary><see cref="HostWindow{TLink}"/> を作る。</summary>
public static class HostWindow
{
    /// <summary>上位とつないでいない。</summary>
    public static HostWindow<TLink> NotLinked<TLink>()
        where TLink : class => new HostWindow<TLink>.NotLinkedWindow();

    /// <summary>上位とつないでいる（頼みと問い合わせを、この窓口へ渡す）。</summary>
    public static HostWindow<TLink> LinkedTo<TLink>(TLink link)
        where TLink : class
    {
        ArgumentNullException.ThrowIfNull(link);
        return new HostWindow<TLink>.LinkedWindow(link);
    }
}
