using FlowHub.Gateway.HostSystem;
using FlowHub.HostLink.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// 上位システムとの通信の設定：報告を送る先の上位の URL と、上位からの窓口を守るキー（docs/domain/host-link.md「上位との通信の方式」、docs/host-protocol.md）。
/// 上位と連携するモード（スタンダードかコネクテッド）を選んだのに、URL がないか読めないとき、キーがないときは、既定で動かさない：起動のときに、ログに残して起動を止める
/// （<see cref="HostConnectionCheck"/>。報告が届かないまま、頼みだけ受けて物を動かさないため。守られていない窓口で、頼みを受けないため）。
/// 仮の上位（シミュレーター。設定の <see cref="SimulatedHostKey"/>）を使うときは、URL は使わず、キーもなくてよい。
/// </summary>
/// <param name="HostUrl">設定に書いた上位の URL（書いていなければ null）。</param>
/// <param name="Key">上位からの窓口を守るキー（書いていないか、空白だけなら、設定していない）。キーの中身は、文字に直しても出ない。</param>
internal sealed record HostConnectionSetting(string? HostUrl, HostAccessKey Key)
{
    /// <summary>報告を送る先の、上位の URL の設定のキー。</summary>
    public const string HostUrlKey = "HostLink:HostUrl";

    /// <summary>上位からの HTTP の窓口を守るキーの設定のキー。</summary>
    public const string ApiKeyKey = "HostLink:ApiKey";

    /// <summary>キーを入れ替えるあいだだけ、一緒に受け付ける、前のキーの設定のキー。</summary>
    public const string PreviousApiKeyKey = "HostLink:PreviousApiKey";

    /// <summary>上位の代わりに、仮の上位（シミュレーター）を使うかの設定のキー。</summary>
    public const string SimulatedHostKey = "Simulator:UseHost";

    /// <summary>何も書いていない設定（インテグレーテッドのとき）。</summary>
    public static HostConnectionSetting None { get; } = new(null, HostAccessKey.NotConfigured);

    /// <summary>設定に書いた値から作る。</summary>
    /// <param name="hostUrl">設定に書いた上位の URL。書いていなければ null。</param>
    /// <param name="apiKey">設定に書いたキー。書いていなければ null。</param>
    /// <param name="previousApiKey">設定に書いた、入れ替える前のキー。書いていなければ null。今のキーがなければ、効かない。</param>
    public static HostConnectionSetting Read(string? hostUrl, string? apiKey, string? previousApiKey = null)
    {
        var key = string.IsNullOrWhiteSpace(apiKey) ? HostAccessKey.NotConfigured : HostAccessKey.Of(apiKey);
        return new(hostUrl, string.IsNullOrWhiteSpace(previousApiKey) ? key : key.AlsoAccepting(previousApiKey));
    }
}

/// <summary>上位へ報告を送る先。</summary>
internal abstract record HostReportRoute
{
    private HostReportRoute()
    {
    }

    /// <summary>上位と連携していないので、報告を送らない。</summary>
    public sealed record NoReports : HostReportRoute;

    /// <summary>プロセスの中の、仮の上位（シミュレーター）。</summary>
    public sealed record Simulated : HostReportRoute;

    /// <summary>設定した上位の URL へ、HTTP で送る。</summary>
    public sealed record Http(Uri Url) : HostReportRoute;
}

/// <summary>確かめを通った、上位システムとの通信の決めごと。</summary>
/// <param name="Reports">上位へ報告を送る先。</param>
/// <param name="Key">上位からの窓口を守るキー（設定していなければ、窓口はすべて断る）。</param>
internal sealed record HostConnection(HostReportRoute Reports, HostAccessKey Key);

/// <summary>
/// 起動のときに、上位システムとの通信の設定を確かめる。上位と連携するモード（スタンダードかコネクテッド）を選んだのに、上位の URL がないか読めない、キーがない、のどれかなら、
/// どの設定が悪いかをログに残して、起動を止める（上位システムとの連携のモードの設定の誤り <see cref="HostLinkModeCheck"/> と同じ流儀）。
/// </summary>
internal static partial class HostConnectionCheck
{
    /// <summary>起動を止めたときの、例外のわけの頭。</summary>
    public const string Stopped = "上位システムとの通信の設定が誤っているので、起動を中止しました。";

    /// <summary>上位との通信の決めごとを返す。誤りがあれば、すべてログに残してから例外にする。</summary>
    /// <exception cref="InvalidOperationException">上位と連携するモード（スタンダードかコネクテッド）を選んだのに、上位の URL がないか読めない、またはキーがないとき。</exception>
    /// <param name="simulatedHost">上位の代わりに、プロセスの中の仮の上位（シミュレーター）へ報告を送るか（設定の Simulator:UseHost）。</param>
    public static HostConnection Require(HostLinkModes modes, HostConnectionSetting setting, bool simulatedHost, ILogger logger) =>
        Require(modes, WorkHostChoice.None, setting, simulatedHost, logger);

    /// <summary>
    /// 上位との通信の決めごとを返す。ワークのインテグレーテッドで上位とつなぐとき（<paramref name="workHost"/>）も、スタンダードと同じく、
    /// 上位の URL とキーを確かめる（docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）。
    /// </summary>
    /// <param name="workHost">ワークのインテグレーテッドで、上位とつなぐか（ワークのモードがインテグレーテッドでなければ、つながない）。</param>
    /// <exception cref="InvalidOperationException">上位とつなぐのに、上位の URL がないか読めない、またはキーがないとき。</exception>
    public static HostConnection Require(HostLinkModes modes, WorkHostChoice workHost, HostConnectionSetting setting, bool simulatedHost, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(modes);
        ArgumentNullException.ThrowIfNull(setting);
        ArgumentNullException.ThrowIfNull(logger);

        // 上位と連携する種類がなく、インテグレーテッドで上位とつなぐのでもなければ、報告は送らない。窓口は、キーがあれば開く（頼みには「連携していない」と答える）
        if (!new HostLinkProfile(modes, workHost == WorkHostChoice.Linked).SendsReports)
        {
            return new HostConnection(new HostReportRoute.NoReports(), setting.Key);
        }

        // 仮の上位を使うなら、URL は使わず、キーもなくてよい（キーがなければ、HTTP の窓口はすべて断る）
        if (simulatedHost)
        {
            return new HostConnection(new HostReportRoute.Simulated(), setting.Key);
        }

        List<string> problems = [];
        var url = UrlOf(setting.HostUrl, problems);
        if (!setting.Key.IsConfigured)
        {
            problems.Add($"{HostConnectionSetting.ApiKeyKey} がありません。上位システムからの窓口を守るキーを書いてください（上位システムは、同じキーを HTTP のヘッダー {HostEndpoints.KeyHeader} に付けて送ります）。");
        }

        if (url is not null && problems.Count == 0)
        {
            return new HostConnection(new HostReportRoute.Http(url), setting.Key);
        }

        foreach (var problem in problems)
        {
            LogStopped(logger, problem);
        }

        throw new InvalidOperationException(Stopped + string.Concat(problems));
    }

    /// <summary>設定に書いた上位の URL を読む。ないか読めなければ、わけを足して null。</summary>
    private static Uri? UrlOf(string? written, List<string> problems)
    {
        if (string.IsNullOrWhiteSpace(written))
        {
            problems.Add($"{HostConnectionSetting.HostUrlKey} がありません。上位システムと連携するときは、報告を送る先の上位の URL を書いてください（開発で仮の上位を使うなら、{HostConnectionSetting.SimulatedHostKey} を true にします）。");
            return null;
        }

        if (Uri.TryCreate(written.Trim(), UriKind.Absolute, out var url) && HttpHostReportSink.IsUsable(url))
        {
            return url;
        }

        problems.Add($"{HostConnectionSetting.HostUrlKey} の「{written}」は読めません。http か https の、絶対の URL を書いてください。");
        return null;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "上位システムとの通信の設定が誤っているので、起動を中止します。{Problem}")]
    private static partial void LogStopped(ILogger logger, string problem);
}
