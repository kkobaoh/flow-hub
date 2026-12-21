using System.Globalization;
using System.Text.Json.Nodes;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FlowHub.Gateway.Agv;

/// <summary>
/// AGV との通信の HTTP の窓口（docs/agv-protocol.md）。AGV がコマンドと位置を GET で取りに来て、通知を POST で送ってくる。
/// </summary>
/// <remarks>通信の形（JSON）は、この窓口で交通整理の公開の形（<see cref="IAgvLink"/>）に写す。</remarks>
public static class AgvEndpoints
{
    private const string JsonContentType = "application/json";

    /// <summary>
    /// AGV との通信の窓口を登録する。
    /// </summary>
    public static RouteGroupBuilder MapAgvEndpoints(
        this IEndpointRouteBuilder endpoints, IAgvLink traffic, AgvEndpointOptions options, TimeProvider timeProvider, IGatewayAlerts alerts)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(alerts);
        ArgumentNullException.ThrowIfNull(traffic);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);

        var group = endpoints.MapGroup("/agv/{agvSerialNumber}");

        // URL の AGV のシリアルナンバーが空白だけなら、形の誤りとして 400 で断る（例外の 500 にしない。推奨で決定（2026-12-17））
        group.AddEndpointFilter(async (context, next) =>
            string.IsNullOrWhiteSpace(context.HttpContext.Request.RouteValues["agvSerialNumber"] as string)
                ? Results.BadRequest()
                : await next(context).ConfigureAwait(false));
        group.MapGet("/commands", (string agvSerialNumber, string? lastReceived, CancellationToken cancellationToken) =>
            GetCommandsAsync(traffic, options, timeProvider, agvSerialNumber, lastReceived, cancellationToken));
        group.MapGet("/position", (string agvSerialNumber, CancellationToken cancellationToken) =>
            GetPositionAsync(traffic, agvSerialNumber, cancellationToken));
        group.MapPost("/notifications", (string agvSerialNumber, HttpRequest request, CancellationToken cancellationToken) =>
            PostNotificationAsync(traffic, alerts, agvSerialNumber, request, cancellationToken));
        return group;
    }

    /// <summary>
    /// コマンドを取りに来た（ロングポーリング）。渡すコマンドがあればすぐに返し、なければできるまで待つ。待つ時間を過ぎたら空の配列を返す。
    /// </summary>
    private static async Task<IResult> GetCommandsAsync(
        IAgvLink traffic, AgvEndpointOptions options, TimeProvider timeProvider, string agvSerialNumber, string? lastReceived, CancellationToken cancellationToken)
    {
        if (!long.TryParse(lastReceived, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var last) || last < -1)
        {
            return Results.BadRequest();
        }

        var id = new AgvSerialNumber(agvSerialNumber);
        var deadline = timeProvider.GetUtcNow() + options.CommandWait;
        if (await traffic.ContactAsync(id, cancellationToken).ConfigureAwait(false) == AgvLinkContact.Unconfigured)
        {
            // 種類が決まっていない AGV には、切り離しの AGV と同じく、コマンドを渡さない（待つ時間を過ぎたら空の並び）
            await Task.Delay(options.CommandWait, timeProvider, cancellationToken).ConfigureAwait(false);
            return Json(AgvMessages.Commands([]));
        }

        while (true)
        {
            // 取り逃しのないよう、コマンドを取り出す前に、次の変化を待つ準備をしておく
            var changed = traffic.NextChangeAsync(id);
            var commands = await traffic.TakeCommandsAsync(id, last, cancellationToken).ConfigureAwait(false);
            var remaining = deadline - timeProvider.GetUtcNow();
            if (commands.Count > 0 || remaining <= TimeSpan.Zero)
            {
                return Json(AgvMessages.Commands(commands));
            }

            await WaitAsync(changed, remaining, timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 状態が変わるか、時間が過ぎるまで待つ。
    /// </summary>
    private static async Task WaitAsync(Task changed, TimeSpan timeout, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        using var delayCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delay = Task.Delay(timeout, timeProvider, delayCancellation.Token);
        await Task.WhenAny(changed, delay).ConfigureAwait(false);
        await delayCancellation.CancelAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// 位置を取りに来た（再起動したとき）。最後に把握していた位置を返す。わからなければ 204。
    /// </summary>
    private static async Task<IResult> GetPositionAsync(IAgvLink traffic, string agvSerialNumber, CancellationToken cancellationToken)
    {
        var id = new AgvSerialNumber(agvSerialNumber);
        if (await traffic.ContactAsync(id, cancellationToken).ConfigureAwait(false) == AgvLinkContact.Unconfigured)
        {
            return Results.NoContent(); // 種類が決まっていない AGV の位置は、わからない
        }

        return await traffic.PositionAsync(id, cancellationToken).ConfigureAwait(false) switch
        {
            AgvLinkPositionAnswer.Known known => Json(AgvMessages.Position(known.Position)),
            AgvLinkPositionAnswer.UnknownPosition => Results.NoContent(),
            var answer => throw new InvalidOperationException($"知らない位置の答えです（{answer}）。"),
        };
    }

    /// <summary>
    /// 通知（完了、エラー、充電残量）が届いた。形式が読めなければ、受け付けずに知らせて 400。受け付けても、無視しても 204 を返す。
    /// </summary>
    private static async Task<IResult> PostNotificationAsync(IAgvLink traffic, IGatewayAlerts alerts, string agvSerialNumber, HttpRequest request, CancellationToken cancellationToken)
    {
        var id = new AgvSerialNumber(agvSerialNumber);
        switch (traffic.Sender(id))
        {
            case AgvLinkSender.Registered:
                break;
            case AgvLinkSender.Unconfigured:
                return Results.NoContent(); // 種類が決まっていない AGV の通知は、受けて無視する
            case AgvLinkSender.Unknown:
                return Results.NotFound(); // 知らない AGV の通知では、登録しない
            default:
                throw new InvalidOperationException("知らない AGV の扱いです。");
        }

        using var reader = new StreamReader(request.Body);
        var body = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        var notification = AgvMessages.ParseNotification(body);
        if (notification is null)
        {
            await alerts.UnreadableAgvNotificationAsync(id, body, cancellationToken).ConfigureAwait(false);
            return Results.BadRequest();
        }

        await traffic.ReportAsync(id, notification, cancellationToken).ConfigureAwait(false);
        return Results.NoContent();
    }

    private static IResult Json(JsonObject json) => Results.Content(json.ToJsonString(), JsonContentType);
}
