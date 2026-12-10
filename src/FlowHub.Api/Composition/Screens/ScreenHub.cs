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
        connections.Active[Context.ConnectionId] = new ScreenConnection(session, Context);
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

/// <summary>つないでいる1つの画面（だれのログインか、と、切るための SignalR のつながり）。</summary>
internal sealed record ScreenConnection(UserSession Session, HubCallerContext Context);

/// <summary>
/// つないでいる画面の一覧（つながりの番号から）。
/// </summary>
internal sealed class ScreenConnections
{
    internal ConcurrentDictionary<string, ScreenConnection> Active { get; } = new();

    /// <summary>
    /// その利用者たちの画面とのつながりを切る（ロールやパーミッションを保存したとき）。画面はつなぎ直して、パーミッションを読み直す
    /// （docs/screens.md「共通の認可規則」）。
    /// </summary>
    internal void Disconnect(IReadOnlySet<string> userIds)
    {
        ArgumentNullException.ThrowIfNull(userIds);
        foreach (var (id, connection) in Active.ToArray())
        {
            if (userIds.Contains(connection.Session.UserId))
            {
                // 一覧から外してから切る（切ったあとの様子を、もう送らないため）
                Active.TryRemove(id, out _);
                connection.Context.Abort();
            }
        }
    }
}

/// <summary>
/// SignalR のハブを通して、つないでいるすべての画面へ送る。
/// </summary>
internal sealed class HubScreenBroadcast(IHubContext<ScreenHub> hub, ScreenConnections connections, IUserLogins users) : IScreenBroadcast
{
    public Task SendAsync(string method, object payload, CancellationToken cancellationToken) =>
        Task.WhenAll(connections.Active.GroupBy(c => c.Value.Session).Select(async group =>
        {
            var account = await users.GetCurrentAccountAsync(group.Key, cancellationToken).ConfigureAwait(false);
            if (account is not null && ScreenAccess.Project(new(method, payload), account.Permissions) is { } visible)
                await hub.Clients.Clients(group.Select(c => c.Key).ToArray()).SendAsync(method, visible, cancellationToken).ConfigureAwait(false);
        }));
}
