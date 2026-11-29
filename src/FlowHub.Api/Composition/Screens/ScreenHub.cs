using Microsoft.AspNetCore.SignalR;

namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// 画面とつなぐ SignalR のハブ（<c>/hubs/screen</c>）。サーバーから画面へ、様子を送るだけに使う。
/// 画面からの操作は、HTTP の窓口を通す。
/// </summary>
/// <remarks>
/// 画面がつないだとき（つなぎ直したときも）に、今の様子を丸ごと送る。
/// 通常ログイン済みの利用者が接続できる。
/// </remarks>
internal sealed class ScreenHub(ScreenFeed feed) : Hub
{
    public override async Task OnConnectedAsync()
    {
        foreach (var message in feed.Current())
        {
            await Clients.Caller.SendAsync(message.Method, message.Payload, Context.ConnectionAborted).ConfigureAwait(false);
        }

        await base.OnConnectedAsync().ConfigureAwait(false);
    }
}

/// <summary>
/// SignalR のハブを通して、つないでいるすべての画面へ送る。
/// </summary>
internal sealed class HubScreenBroadcast(IHubContext<ScreenHub> hub) : IScreenBroadcast
{
    public Task SendAsync(string method, object payload, CancellationToken cancellationToken) =>
        hub.Clients.All.SendAsync(method, payload, cancellationToken);
}
