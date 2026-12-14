using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using FlowHub.HostLink.Contracts;

namespace FlowHub.Gateway.HostSystem;

/// <summary>
/// 上位へ報告を送るポートの本物：設定した上位の URL へ、報告の JSON を HTTP で POST する（docs/host-protocol.md「報告」）。
/// 成功の状態コード（2xx）が返れば、届いた。ほか（つながらない、成功でない状態コード、決めた時間のうちに返事がない）は、届かなかったものとして例外にする
/// （報告の帳面が、決めた間隔で、同じ連番で送り直す）。
/// </summary>
public sealed class HttpHostReportSink : IHostReportSink, IDisposable
{
    private readonly HttpClient _client = new() { Timeout = Timeout.InfiniteTimeSpan }; // 待つ時間は、手で進められる時計（TimeProvider）で切る
    private readonly Uri _url;
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _timeProvider;

    /// <param name="url">報告を送る先の、上位の URL（http か https の、絶対の URL）。</param>
    /// <param name="timeout">上位の返事を待つ時間（外部との通信の決まりと同じ）。</param>
    /// <exception cref="ArgumentException">URL が、http か https の絶対の URL でないとき。</exception>
    /// <exception cref="ArgumentOutOfRangeException">待つ時間が 0 以下のとき。</exception>
    public HttpHostReportSink(Uri url, TimeSpan timeout, TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(url);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);
        if (!IsUsable(url))
        {
            throw new ArgumentException("上位の URL は、http か https の、絶対の URL にしてください。", nameof(url));
        }

        _url = url;
        _timeout = timeout;
        _timeProvider = timeProvider;
    }

    /// <summary>報告を送る先にできる URL か（http か https の、絶対の URL）。</summary>
    public static bool IsUsable(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        return url.IsAbsoluteUri && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps);
    }

    public Task SendAsync(HostReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        return PostAsync(HostMessages.Report(report), cancellationToken);
    }

    public Task CheckAsync(CancellationToken cancellationToken) => PostAsync(HostMessages.Check(_timeProvider.GetUtcNow()), cancellationToken);

    public void Dispose() => _client.Dispose();

    private async Task PostAsync(JsonObject json, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(_timeout, _timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        using var content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json");
        try
        {
            using var response = await _client.PostAsync(_url, content, linked.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new HttpRequestException(
                    string.Create(CultureInfo.InvariantCulture, $"上位システムが、成功でない状態コード（{(int)response.StatusCode}）を返しました。"), null, response.StatusCode);
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException(string.Create(CultureInfo.InvariantCulture, $"上位システムから、{_timeout.TotalSeconds} 秒たっても返事がありません。"));
        }
    }
}
