using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>画面の操作の答え（<c>{ "result": "…" }</c>）。版を進めるかを、答えから決めるために読む。</summary>
internal interface IOperationOutcome
{
    string Result { get; }
}

/// <summary>
/// 画面で直す設定の、タブごとの版（docs/domain/system.md「設定を2人が同時に保存したとき」。2026-12-19 にタブごとと決定）。
/// 画面は、編集を始めたときのタブの版を <see cref="Header"/> に添えて保存する。そのあいだにほかの人が同じタブを保存して版が進んでいたら、
/// 何も変えずに <see cref="Stale"/>（ほかの人が変えました）で断る。版は、変えたとき（<c>saved</c>・<c>deleted</c>）だけ進める。
/// </summary>
/// <remarks>
/// 版は DB に残さない。起動のたびに、起動ごとに違う印から数え直すので、再起動の前に読んだ版の保存は断る（読み直してもらう）。
/// 確かめてから保存し終えるまで、設定の保存は1つずつ行う（2人が同時に確かめて、両方とも通ることがないように）。
/// </remarks>
/// <param name="logger">断ったこと（版を添えていない、ほかの人が先に保存した）を残すログ（画面にも知らせる。基本の原則5）。</param>
internal sealed partial class SettingsRevisions(ILogger logger) : IDisposable
{
    /// <summary>読んだときの版を添える HTTP のヘッダー。</summary>
    public const string Header = "X-FlowHub-Revision";

    /// <summary>読んだあとに、ほかの人が同じタブを保存していた（何も変えていない）。</summary>
    public const string Stale = "stale";

    /// <summary>消耗品の構成の画面のタブ（画面の <c>tabs.ts</c> と同じ名前）。</summary>
    public static readonly IReadOnlyList<string> ConfigurationTabs =
        ["process", "kind", "plate", "variety", "device", "station", "deviceWork", "loader", "recipe", "workSize", "frameType"];

    /// <summary>AGV と AGV の種類の登録の画面のタブ。</summary>
    public static readonly IReadOnlyList<string> FleetTabs = ["agv", "agvType"];

    /// <summary>装置の画面のストッカーの設定（装置ごとの設定をまとめて、1つの版）。</summary>
    public const string StockerTab = "stocker";

    private const string StockerSettingSuffix = "/stocker-setting";

    /// <summary>保存の口の始まりと、そのタブ（長いものから比べる）。</summary>
    private static readonly (string Prefix, string Tab)[] Routes =
    [
        ("/configuration/process-types", "process"),
        ("/configuration/kinds", "kind"),
        ("/configuration/plate-types", "plate"),
        ("/configuration/plate-carrier", "plate"),
        ("/configuration/varieties", "variety"),
        ("/configuration/expected-arrivals", "variety"),
        ("/configuration/devices", "device"),
        ("/configuration/stations", "station"),
        ("/configuration/station-selection", "station"),
        ("/configuration/device-work-settings", "deviceWork"),
        ("/configuration/work-carriers", "deviceWork"),
        ("/configuration/loaders", "loader"),
        ("/configuration/recipes", "recipe"),
        ("/configuration/work-designation-source", "recipe"),
        ("/configuration/work-sizes", "workSize"),
        ("/configuration/frame-types", "frameType"),
        ("/agv-types", "agvType"),
        ("/agv-registrations", "agv"),
    ];

    private readonly string _boot = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(6));
    private readonly Dictionary<string, long> _counters = ConfigurationTabs.Concat(FleetTabs).Append(StockerTab).ToDictionary(tab => tab, _ => 0L, StringComparer.Ordinal);
    private readonly Lock _countersLock = new();
    private readonly SemaphoreSlim _saving = new(1, 1);

    /// <summary>答えの形（断るとき）。</summary>
    internal sealed record Response(string Result) : IOperationOutcome;

    /// <summary>そのタブの今の版（中身のない文字。比べるだけに使う）。</summary>
    /// <exception cref="ArgumentException">知らないタブのとき。</exception>
    public string Current(string tab)
    {
        lock (_countersLock)
        {
            return _counters.TryGetValue(tab, out var count) ? $"{_boot}-{count}" : throw new ArgumentException($"知らないタブです（{tab}）。", nameof(tab));
        }
    }

    /// <summary>
    /// 画面へ送る様子（設定のデータとタブの版）を、保存の途中には読まず、保存して版を進め終えてから読む（データと版をそろえるため）。
    /// 保存の途中に読むと「新しいデータ・古い版」を送ってしまい、保存した人がすぐ同じタブを直すと、自分の保存で断られる（2026-12-20 に E2E で見つけた）。
    /// </summary>
    /// <remarks>読むのは短いので、保存（DB に書く）が終わるまで、呼んだスレッドで待つ。読む関数の中から保存しない。</remarks>
    public T ReadConsistent<T>(Func<T> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        _saving.Wait();
        try
        {
            return read();
        }
        finally
        {
            _saving.Release();
        }
    }

    /// <summary>画面へ送る、タブごとの今の版。</summary>
    public TabRevisions Of(IReadOnlyList<string> tabs) => new(tabs.ToDictionary(tab => tab, Current, StringComparer.Ordinal));

    /// <summary>保存の口（URL のパス）のタブ。</summary>
    /// <exception cref="InvalidOperationException">版を持たない口のとき（組み立ての誤り）。</exception>
    public static string TabOf(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.StartsWith("/devices/", StringComparison.Ordinal) && path.EndsWith(StockerSettingSuffix, StringComparison.Ordinal))
        {
            return StockerTab;
        }

        foreach (var (prefix, tab) in Routes)
        {
            if (path.Equals(prefix, StringComparison.Ordinal) || path.StartsWith(prefix + "/", StringComparison.Ordinal))
            {
                return tab;
            }
        }

        throw new InvalidOperationException($"版を持つタブの決まっていない、設定の保存の口です（{path}）。");
    }

    /// <summary>
    /// 読んだときの版を確かめてから保存する。版を添えていなければ形の誤り（400）、ほかの人が先に保存していたら <see cref="Stale"/> で断る（どちらも、保存しない）。
    /// 保存して変えたら（答えが <c>saved</c>・<c>deleted</c>）、そのタブの版を進める。
    /// </summary>
    public async ValueTask<object?> GuardAsync(string tab, string? presented, Func<ValueTask<object?>> save)
    {
        ArgumentNullException.ThrowIfNull(save);
        if (string.IsNullOrWhiteSpace(presented))
        {
            LogMissing(logger, tab);
            return Results.BadRequest(new Response("invalid"));
        }

        await _saving.WaitAsync().ConfigureAwait(false);
        try
        {
            var current = Current(tab);
            if (presented != current)
            {
                LogStale(logger, tab, presented, current);
                return Results.Json(new Response(Stale));
            }

            var response = await save().ConfigureAwait(false);
            if (response is IValueHttpResult { Value: IOperationOutcome { Result: "saved" or "deleted" } })
            {
                lock (_countersLock)
                {
                    _counters[tab]++;
                }
            }

            return response;
        }
        finally
        {
            _saving.Release();
        }
    }

    public void Dispose() => _saving.Dispose();

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの設定の保存（タブ {Tab}）を、版を添えていないので断りました（何も変えていません）。")]
    private static partial void LogMissing(ILogger logger, string tab);

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの設定の保存（タブ {Tab}）を、読んだあとにほかの人が同じタブを変えていたので断りました（何も変えていません。添えた版 {Presented}、今の版 {Current}）。")]
    private static partial void LogStale(ILogger logger, string tab, string presented, string current);
}

/// <summary>画面へ送る、タブごとの版（タブの名前 → 版）。中身で比べる。</summary>
internal sealed record TabRevisions(IReadOnlyDictionary<string, string> Tokens)
{
    public static readonly TabRevisions Empty = new(new Dictionary<string, string>(StringComparer.Ordinal));

    public bool Equals(TabRevisions? other) =>
        other is not null && Tokens.Count == other.Tokens.Count && Tokens.All(pair => other.Tokens.TryGetValue(pair.Key, out var token) && token == pair.Value);

    public override int GetHashCode() => Tokens.Count;
}

/// <summary>設定の保存の口に、版の確かめを付ける。</summary>
internal static class SettingsRevisionEndpoints
{
    /// <summary>
    /// グループの POST（保存の口）に、版の確かめを付ける。ページの権限を確かめたあとに付ける（ログインしていない人には、今までどおり 401 を返す）。
    /// 操作の権限と CSRF は、版を確かめたあと、内側のグループで確かめる。
    /// </summary>
    public static RouteGroupBuilder RequireRevision(this RouteGroupBuilder group, SettingsRevisions revisions)
    {
        ArgumentNullException.ThrowIfNull(revisions);
        return group.AddEndpointFilter(async (invocation, next) =>
        {
            var request = invocation.HttpContext.Request;
            if (!HttpMethods.IsPost(request.Method))
            {
                return await next(invocation).ConfigureAwait(false);
            }

            var tab = SettingsRevisions.TabOf(request.Path.Value ?? string.Empty);
            return await revisions.GuardAsync(tab, request.Headers[SettingsRevisions.Header].ToString(), () => next(invocation)).ConfigureAwait(false);
        });
    }
}
