using System.Collections.Concurrent;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Infrastructure;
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
internal sealed class ScreenHub(ScreenFeed feed, ScreenConnections connections, IUserLogins users) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var session = UserLoginEndpoints.ReadTicket(Context.User);
        if (session is null) { Context.Abort(); return; }
        connections.Active[Context.ConnectionId] = session;
        foreach (var message in feed.Current())
        {
            var account = await users.GetCurrentAccountAsync(session, Context.ConnectionAborted).ConfigureAwait(false);
            if (account is null) { Context.Abort(); return; }
            if (ScreenAccess.Project(message, account.Permissions) is { } payload)
                await Clients.Caller.SendAsync(message.Method, payload, Context.ConnectionAborted).ConfigureAwait(false);
        }

        await base.OnConnectedAsync().ConfigureAwait(false);
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        connections.Active.TryRemove(Context.ConnectionId, out _);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>
/// SignalR のハブを通して、つないでいるすべての画面へ送る。
/// </summary>
internal sealed class ScreenConnections
{
    internal ConcurrentDictionary<string, UserSession> Active { get; } = new();
}

internal sealed class HubScreenBroadcast(IHubContext<ScreenHub> hub, ScreenConnections connections, IUserLogins users) : IScreenBroadcast
{
    public Task SendAsync(string method, object payload, CancellationToken cancellationToken) =>
        Task.WhenAll(connections.Active.GroupBy(c => c.Value).Select(async group =>
        {
            var account = await users.GetCurrentAccountAsync(group.Key, cancellationToken).ConfigureAwait(false);
            if (account is not null && ScreenAccess.Project(new(method, payload), account.Permissions) is { } visible)
                await hub.Clients.Clients(group.Select(c => c.Key).ToArray()).SendAsync(method, visible, cancellationToken).ConfigureAwait(false);
        }));
}
