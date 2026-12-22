using FlowHub.Notifications.Contracts;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FlowHub.Api.Composition;

/// <summary>
/// 画面のメッセージを、どこまで見たか（メッセージの番号）を、ログインした人ごとに読む・進める HTTP の窓口
/// （docs/screens.md「メッセージの列」）。どの端末でログインしても同じにし、再起動しても残す。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><c>GET /messages/seen</c>：<c>{ "seenUpTo": 番号 }</c>。まだ残していなければ 0（すべて「まだ見ていない」）。</item>
/// <item><c>POST /messages/seen</c>（<c>{ "seenUpTo": 番号 }</c>、CSRF トークン）：進めて、残した番号を <c>{ "seenUpTo": 番号 }</c> で返す。
/// 前より小さい番号なら、戻さずに前の番号を返す。負の番号とトークンが正しくないときは 400、
/// まだ知らせていない番号は 200 と <c>{ "result": "notYetPosted" }</c>（業務の断り。2026-12-21）。</item>
/// </list>
/// メッセージは、だれでも（ログインしていれば）見るので、パーミッションは確かめない。
/// </remarks>
internal static class MessageEndpoints
{
    internal sealed record SeenRequest(long? SeenUpTo);

    public static RouteGroupBuilder MapMessageEndpoints(this IEndpointRouteBuilder endpoints, INoticeSeenMarks seenMarks)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(seenMarks);

        var group = endpoints.MapGroup("/messages").RequireAuthorization(UserLoginEndpoints.Ready);
        group.MapGet("/seen", async (HttpContext context, CancellationToken token) =>
            Results.Json(new { seenUpTo = await seenMarks.SeenUpToAsync(ReaderOf(context), token).ConfigureAwait(false) }));
        group.MapPost("/seen", async (SeenRequest request, HttpContext context, IAntiforgery csrf, CancellationToken token) =>
        {
            if (!await csrf.IsRequestValidAsync(context).ConfigureAwait(false) || request.SeenUpTo is not { } upTo || upTo < 0)
            {
                return Results.BadRequest();
            }

            return await seenMarks.AdvanceAsync(ReaderOf(context), upTo, token).ConfigureAwait(false) switch
            {
                SeenAdvanceResult.Advanced advanced => Results.Json(new { seenUpTo = advanced.SeenUpTo }),
                SeenAdvanceResult.NotYetPosted => Results.Json(new { result = "notYetPosted" }), // 業務の断りは 200 と result（2026-12-21）
                _ => throw new InvalidOperationException("未対応の、どこまで見たかを進めた結果です。"),
            };
        });
        return group;
    }

    /// <summary>ログインしている人（認可を通ったあとなので、ログインの Cookie は読める）。</summary>
    private static NoticeReader ReaderOf(HttpContext context) =>
        new(UserLoginEndpoints.ReadTicket(context.User)?.UserId ?? throw new InvalidOperationException("ログインしている人を読めません。"));
}
