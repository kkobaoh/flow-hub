using System.Net;
using System.Text;

namespace FlowHub.AgvSimulator;

/// <summary>通知を送った結果。</summary>
internal enum NotifyResult
{
    /// <summary>受け付けられた（重複や古い通知として無視されたときも含む）。</summary>
    Accepted,

    /// <summary>断られた（読めない、登録されていない）。送り直しても同じなので、送り直さない。</summary>
    Rejected,
}

/// <summary>システムとのやり取り（docs/agv-protocol.md の 1〜3）。つながらないときは <see cref="HttpRequestException"/>、時間切れは <see cref="TimeoutException"/>。</summary>
internal interface IAgvServer
{
    /// <summary>コマンドを取りに行く（渡すコマンドがなければ、システムが待ってから空で返す）。</summary>
    Task<CommandBatch> GetCommandsAsync(long lastReceived, CancellationToken cancellationToken);

    /// <summary>システムが把握していた位置を聞く。わからなければ null。</summary>
    Task<AgvPosition?> GetPositionAsync(CancellationToken cancellationToken);

    /// <summary>通知を送る。</summary>
    /// <param name="sequence">通知の連番（1 から1つずつ増える。送り直すときは、同じ連番。docs/agv-protocol.md「通知の連番」）。</param>
    Task<NotifyResult> NotifyAsync(AgvNotification notification, long sequence, CancellationToken cancellationToken);
}

/// <summary>HTTP でシステムとやり取りする。</summary>
/// <param name="http">BaseAddress にシステムの URL を入れたもの。時間切れは、ここではなく <paramref name="timeouts"/> で決める。</param>
internal sealed class HttpAgvServer(HttpClient http, string agvSerialNumber, HttpAgvServer.Timeouts timeouts) : IAgvServer
{
    /// <summary>応答を待つ時間。コマンドを取りに行くときは、システムが待つ時間（既定 25秒）より長くする。</summary>
    public sealed record Timeouts(TimeSpan Poll, TimeSpan Other)
    {
        public static readonly Timeouts Default = new(Poll: TimeSpan.FromSeconds(40), Other: TimeSpan.FromSeconds(10));
    }

    private string Base => $"agv/{Uri.EscapeDataString(agvSerialNumber)}";

    public async Task<CommandBatch> GetCommandsAsync(long lastReceived, CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, $"{Base}/commands?lastReceived={lastReceived}", content: null, timeouts.Poll, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return AgvWire.ReadCommands(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task<AgvPosition?> GetPositionAsync(CancellationToken cancellationToken)
    {
        using var response = await SendAsync(HttpMethod.Get, $"{Base}/position", content: null, timeouts.Other, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return response.StatusCode == HttpStatusCode.NoContent
            ? null
            : AgvWire.ReadPosition(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
    }

    public async Task<NotifyResult> NotifyAsync(AgvNotification notification, long sequence, CancellationToken cancellationToken)
    {
        using var content = new StringContent(AgvWire.Write(notification, sequence), Encoding.UTF8, "application/json");
        using var response = await SendAsync(HttpMethod.Post, $"{Base}/notifications", content, timeouts.Other, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
        {
            return NotifyResult.Rejected;
        }

        response.EnsureSuccessStatusCode();
        return NotifyResult.Accepted;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = content };
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            return await http.SendAsync(request, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"{method} {path} の応答が {timeout.TotalSeconds:F0}秒のうちに来ませんでした。");
        }
    }
}
