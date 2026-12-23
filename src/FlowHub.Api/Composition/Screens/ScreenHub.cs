using System.Collections.Concurrent;
using System.Threading.Channels;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Infrastructure;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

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
internal sealed class ScreenHub(ScreenFeed feed, ScreenConnections connections, IUserLogins users, ScreenSender sender) : Hub
{
    public override async Task OnConnectedAsync()
    {
        var session = ScreenAuthorization.ReadTicket(Context.User);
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

        // このあとの変化は、この画面だけの送り口が、順に送る（つながりが切れるまで動く。待たない）
        _ = sender.RunAsync(Context.ConnectionId, connection);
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
    private readonly Channel<ScreenMessage> _outbox = Channel.CreateUnbounded<ScreenMessage>(new UnboundedChannelOptions { SingleReader = true });
    private CurrentAccount? _account;

    /// <summary>この画面へ、まだ送っていない様子（送る順）。送れない画面は <see cref="ScreenSender"/> が切るので、たまり続けない。</summary>
    public ChannelReader<ScreenMessage> Outbox => _outbox.Reader;

    /// <summary>この画面へ送る様子を足す（送り終えるのを待たない）。</summary>
    public void Post(ScreenMessage message) => _outbox.Writer.TryWrite(message);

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
/// 画面ごとの送り口（<see cref="ScreenConnection.Outbox"/>）に足すだけで、送り終えるのを待たない。
/// 受け取りに来ない画面（電波の切れたスマートフォンなど）が、ほかの画面への配信と、操作の後始末を待たせないため（2026-12-22）。
/// </summary>
internal sealed class HubScreenBroadcast(ScreenConnections connections) : IScreenBroadcast
{
    public Task SendAsync(string method, object payload, CancellationToken cancellationToken)
    {
        foreach (var session in connections.Active.Values.Where(c => c.Account is not null).GroupBy(c => c.Session))
        {
            if (ScreenAccess.Project(new(method, payload), session.First().Account!.Permissions) is { } visible)
            {
                foreach (var connection in session)
                {
                    connection.Post(new ScreenMessage(method, visible));
                }
            }
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// 1つの画面へ、送り口にたまった様子を順に送る。決めた長さを待っても送れない画面は切る（画面は、つなぎ直して最新の様子を受け取る）。
/// </summary>
internal sealed partial class ScreenSender(IHubContext<ScreenHub> hub, TimeProvider timeProvider, ILogger<ScreenSender> logger)
{
    /// <summary>1つの様子を送るのを待つ長さ。</summary>
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

    /// <summary>つながりが切れるまで、送り続ける。例外は外へ出さない。</summary>
    public async Task RunAsync(string connectionId, ScreenConnection connection)
    {
        var aborted = connection.Context.ConnectionAborted;
        var client = hub.Clients.Client(connectionId);
        var method = "";
        try
        {
            await foreach (var message in connection.Outbox.ReadAllAsync(aborted).ConfigureAwait(false))
            {
                method = message.Method;
                using var timeout = new CancellationTokenSource(SendTimeout, timeProvider);
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(aborted, timeout.Token);
                await client.SendAsync(message.Method, message.Payload, linked.Token).ConfigureAwait(false);
                timeout.Token.ThrowIfCancellationRequested(); // SignalR は、取り消した送信を例外にせず、終わったことにして返すことがある
            }
        }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested)
        {
            // つながりが切れた。残りは送らない（つなぎ直したら、最新の様子を受け取る）
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            LogSendFailed(logger, exception, method);
            connection.Context.Abort();
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "画面へ様子（{Method}）を送れなかったので、その画面とのつながりを切ります。画面は、つなぎ直したときに最新を受け取ります。")]
    private static partial void LogSendFailed(ILogger logger, Exception exception, string method);
}
