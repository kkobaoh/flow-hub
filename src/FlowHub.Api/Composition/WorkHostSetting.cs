using FlowHub.HostLink.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>ワークのインテグレーテッドで、上位とつなぐか。</summary>
internal enum WorkHostChoice
{
    /// <summary>つながない（スタンドアロン。既定）。</summary>
    None,

    /// <summary>つなぐ（このシステムを1台の装置として、上位と通信する。セルとしての窓口）。</summary>
    Linked,
}

/// <summary>
/// ワークのインテグレーテッドで、上位とつなぐかの設定（docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）。
/// 書いていなければ、つながない（スタンドアロン）。読めない値は、既定で動かさない：起動のときに、ログに残して起動を止める（<see cref="WorkHostCheck"/>）。
/// 使うのは、ワークのモードがインテグレーテッドのときだけ（スタンダード・コネクテッドでは、書いてあっても読まない）。
/// </summary>
internal abstract record WorkHostSetting
{
    /// <summary>設定のキー。</summary>
    public const string Key = "HostLink:WorkHost";

    private WorkHostSetting()
    {
    }

    /// <summary>設定に書いた値から作る（大文字と小文字は区別しない。前後の空白や数字は読まない）。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static WorkHostSetting Read(string? written) => written switch
    {
        null => new Accepted(WorkHostChoice.None),
        _ when string.Equals(written, nameof(WorkHostChoice.None), StringComparison.OrdinalIgnoreCase) => new Accepted(WorkHostChoice.None),
        _ when string.Equals(written, nameof(WorkHostChoice.Linked), StringComparison.OrdinalIgnoreCase) => new Accepted(WorkHostChoice.Linked),
        _ => new Unreadable(written),
    };

    /// <summary>選べる値が書いてある（または、書いていない）。</summary>
    public sealed record Accepted(WorkHostChoice Choice) : WorkHostSetting;

    /// <summary>読めない値が書いてある。ワークのモードがインテグレーテッドなら、起動を止める。</summary>
    /// <param name="Written">設定に書いてあった値。</param>
    public sealed record Unreadable(string Written) : WorkHostSetting;
}

/// <summary>
/// 起動のときに、上位とつなぐかの設定を確かめる。ワークのモードがインテグレーテッドで、読めない値なら、ログに残して起動を止める
/// （上位システムとの連携のモードの設定の誤り <see cref="HostLinkModeCheck"/> と同じ流儀）。
/// </summary>
internal static partial class WorkHostCheck
{
    /// <summary>起動を止めたときの、例外のわけの頭。</summary>
    public const string Stopped = "上位システムとつなぐかの設定が誤っているので、起動を中止しました。";

    /// <summary>
    /// 上位とつなぐかを返す。ワークのモードがインテグレーテッドでなければ、この設定は読まない（つながない。上位とは、搬送の頼みの口でつなぐ）。
    /// </summary>
    /// <exception cref="InvalidOperationException">ワークのモードがインテグレーテッドで、読めない値が書いてあるとき。</exception>
    public static WorkHostChoice Require(HostLinkModes modes, WorkHostSetting setting, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(modes);
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(logger);
        if (modes.Work != HostLinkMode.Integrated)
        {
            return WorkHostChoice.None;
        }

        switch (setting)
        {
            case WorkHostSetting.Accepted { Choice: var choice }:
                return choice;
            case WorkHostSetting.Unreadable { Written: var written }:
                var problem = $"{WorkHostSetting.Key} の「{written}」は読めません。None（つながない。スタンドアロン）か Linked（上位とつなぐ）を書いてください（書かなければ、つながない）。";
                LogStopped(logger, problem);
                throw new InvalidOperationException(Stopped + problem);
            default:
                throw new ArgumentOutOfRangeException(nameof(setting), setting, "知らない、上位とつなぐかの設定です。");
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "上位システムとつなぐかの設定が誤っているので、起動を中止します。{Problem}")]
    private static partial void LogStopped(ILogger logger, string problem);
}
