using FlowHub.HostLink.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// 上位システムとの連携のモードの設定（ワークの搬送と消耗品の搬送で別々。docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」）。
/// 書いていなければ「インテグレーテッド」。読めない値と、まだ作っていないモードは、既定で動かさない：
/// 起動のときに、ログに残して起動を止める（<see cref="HostLinkModeCheck"/>）。
/// 打ち間違いで「インテグレーテッド」として動くと、上位の頼みとこのシステムの判断が、同時に物を動かすため。
/// 待つ時間の設定（<see cref="TimeoutSetting"/>。誤っていたら既定で動く）とは、扱いが違う。
/// </summary>
/// <param name="Key">設定のキー。</param>
internal abstract record HostLinkModeSetting(string Key)
{
    /// <summary>ワークの搬送のモードの設定のキー。</summary>
    public const string WorkKey = "HostLink:WorkMode";

    /// <summary>消耗品の搬送のモードの設定のキー。</summary>
    public const string ConsumableKey = "HostLink:ConsumableMode";

    /// <summary>設定に書く値と、モード（大文字と小文字は区別しない。前後の空白や数字は読まない）。</summary>
    private static readonly IReadOnlyList<(string Written, HostLinkMode Mode)> Names =
    [
        (nameof(HostLinkMode.Integrated), HostLinkMode.Integrated),
        (nameof(HostLinkMode.Standard), HostLinkMode.Standard),
        (nameof(HostLinkMode.Connected), HostLinkMode.Connected),
    ];

    /// <summary>ワークの搬送で、もう作ってあって選べるモード（コネクテッドまで）。</summary>
    private static readonly IReadOnlyList<HostLinkMode> BuiltForWork = [HostLinkMode.Integrated, HostLinkMode.Standard, HostLinkMode.Connected];

    /// <summary>消耗品の搬送で、もう作ってあって選べるモード（スタンダードまで。M2c）。コネクテッドは、まだ作っていない。</summary>
    private static readonly IReadOnlyList<HostLinkMode> BuiltForConsumable = [HostLinkMode.Integrated, HostLinkMode.Standard];

    /// <summary>ワークの搬送のモード。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static HostLinkModeSetting Work(string? written) => Parse(WorkKey, written, BuiltForWork);

    /// <summary>消耗品の搬送のモード。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static HostLinkModeSetting Consumable(string? written) => Parse(ConsumableKey, written, BuiltForConsumable);

    private static HostLinkModeSetting Parse(string key, string? written, IReadOnlyList<HostLinkMode> built)
    {
        if (written is null)
        {
            return new Accepted(key, HostLinkMode.Integrated);
        }

        foreach (var (name, mode) in Names)
        {
            if (string.Equals(name, written, StringComparison.OrdinalIgnoreCase))
            {
                return built.Contains(mode) ? new Accepted(key, mode) : new NotBuilt(key, written, mode);
            }
        }

        return new Unreadable(key, written);
    }

    /// <summary>選べるモードが書いてある（または、書いていない）。</summary>
    public sealed record Accepted(string Key, HostLinkMode Mode) : HostLinkModeSetting(Key);

    /// <summary>読めない値が書いてある。起動を止める。</summary>
    /// <param name="Written">設定に書いてあった値。</param>
    public sealed record Unreadable(string Key, string Written) : HostLinkModeSetting(Key);

    /// <summary>まだ作っていないモードが書いてある。起動を止める。</summary>
    /// <param name="Written">設定に書いてあった値。</param>
    /// <param name="Mode">書いてあったモード。</param>
    public sealed record NotBuilt(string Key, string Written, HostLinkMode Mode) : HostLinkModeSetting(Key);
}

/// <summary>
/// 起動のときに、上位システムとの連携のモードの設定を確かめる。読めない値か、まだ作っていないモードがあれば、
/// どの設定のどの値が悪いかをログに残して、起動を止める（既定の「インテグレーテッド」では動かさない）。
/// </summary>
internal static partial class HostLinkModeCheck
{
    /// <summary>起動を止めたときの、例外のわけの頭。</summary>
    public const string Stopped = "上位システムとの連携のモードの設定が誤っているので、起動を中止しました。";

    /// <summary>選べるモードの書き方（誤りを知らせる文に使う）。</summary>
    private const string Choices = "Standard（スタンダード）、Connected（コネクテッド）、Integrated（インテグレーテッド）";

    /// <summary>種類ごとのモードを返す。誤りがあれば、すべてログに残してから例外にする。</summary>
    /// <exception cref="InvalidOperationException">読めない値か、まだ作っていないモードが書いてあるとき。</exception>
    public static HostLinkModes Require(HostLinkModeSetting work, HostLinkModeSetting consumable, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(consumable);
        ArgumentNullException.ThrowIfNull(logger);

        if (work is HostLinkModeSetting.Accepted { Mode: var workMode } && consumable is HostLinkModeSetting.Accepted { Mode: var consumableMode })
        {
            return new HostLinkModes(workMode, consumableMode);
        }

        var problems = new[] { work, consumable }.Where(s => s is not HostLinkModeSetting.Accepted).Select(ProblemOf).ToArray();
        foreach (var problem in problems)
        {
            LogStopped(logger, problem);
        }

        throw new InvalidOperationException(Stopped + string.Concat(problems));
    }

    /// <summary>どの設定のどの値が、なぜ悪いか。</summary>
    private static string ProblemOf(HostLinkModeSetting setting) => setting switch
    {
        HostLinkModeSetting.Unreadable unreadable =>
            $"{unreadable.Key} の「{unreadable.Written}」は読めません。{Choices} のどれかを書いてください（書かなければ、インテグレーテッド）。",
        HostLinkModeSetting.NotBuilt notBuilt =>
            $"{notBuilt.Key} の「{notBuilt.Written}」は、まだ作っていないモードなので選べません。今選べるのは {SelectableText(notBuilt.Key)} です。",
        _ => throw new ArgumentOutOfRangeException(nameof(setting), setting, "誤りのない設定です。"),
    };

    /// <summary>その設定で、今選べるモードの書き方（ワークの搬送はどれも、消耗品の搬送は「スタンダード」と「インテグレーテッド」）。</summary>
    private static string SelectableText(string key) =>
        key == HostLinkModeSetting.WorkKey ? Choices : "Standard（スタンダード）、Integrated（インテグレーテッド）";

    [LoggerMessage(Level = LogLevel.Error, Message = "上位システムとの連携のモードの設定が誤っているので、起動を中止します。{Problem}")]
    private static partial void LogStopped(ILogger logger, string problem);
}
