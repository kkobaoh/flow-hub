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
/// 通常ログイン済みの利用者が接続できる。利用者の情報（パーミッション）は、つないだときに1回だけ読んで覚え、送るたびには読み直さない。
/// 利用者の情報が変わったら（ロールやパーミッションの保存、ロールの変更、仮パスワードの出し直し、パスワードの変更）、その利用者の画面を切り、
/// 画面がつなぎ直して読み直す（R17。2026-12-21 にユーザーが決定）。
/// </remarks>
internal sealed class ScreenHub(ScreenFeed feed, ScreenConnections connections, IUserLogins users) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var session = UserLoginEndpoints.ReadTicket(Context.User);
        if (session is null) { Context.Abort(); return; }

        // 読む前に一覧に入れる（読んだあとで利用者の情報が変わって切られても、取りこぼさないため）。読めるまでは送らない
        var connection = new ScreenConnection(session, Context);
        connections.Active[Context.ConnectionId] = connection;
        var account = await users.GetCurrentAccountAsync(session, Context.ConnectionAborted).ConfigureAwait(false);
        if (account is null) { connections.Active.TryRemove(Context.ConnectionId, out _); Context.Abort(); return; }
        connection.Account = account;
        foreach (var message in feed.Current())
        {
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

/// <summary>つないでいる1つの画面（だれのログインか、つないだときに読んだ利用者の情報、切るための SignalR のつながり）。</summary>
internal sealed class ScreenConnection(UserSession session, HubCallerContext context)
{
    private CurrentAccount? _account;

    public UserSession Session { get; } = session;

    public HubCallerContext Context { get; } = context;

    /// <summary>つないだときに読んだ利用者の情報。読み終えるまでは null（その間は送らない）。</summary>
    public CurrentAccount? Account
    {
        get => Volatile.Read(ref _account);
        set => Volatile.Write(ref _account, value);
    }
}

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
/// SignalR のハブを通して、つないでいるすべての画面へ送る（利用者の情報は、つないだときに読んだものを使う）。
/// </summary>
internal sealed class HubScreenBroadcast(IHubContext<ScreenHub> hub, ScreenConnections connections) : IScreenBroadcast
{
    public Task SendAsync(string method, object payload, CancellationToken cancellationToken) =>
        Task.WhenAll(connections.Active
            .Where(c => c.Value.Account is not null)
            .GroupBy(c => c.Value.Session)
            .Select(async group =>
            {
                if (ScreenAccess.Project(new(method, payload), group.First().Value.Account!.Permissions) is { } visible)
                    await hub.Clients.Clients(group.Select(c => c.Key).ToArray()).SendAsync(method, visible, cancellationToken).ConfigureAwait(false);
            }));
}
