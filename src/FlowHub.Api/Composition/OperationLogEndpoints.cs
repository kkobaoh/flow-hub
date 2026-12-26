using System.Globalization;
using FlowHub.Api.Composition.Screens;
using FlowHub.Identity.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// 画面の操作の記録を読む窓口（管理者だけ）：<c>GET /identity/user/operations</c>。新しい順に、多くて <see cref="PageSize"/> 件。
/// 絞り込み（どれも省ける）：<c>user</c>（ユーザー ID。ぴったり同じもの）、<c>text</c>（操作の名前か相手に含む文字。操作の名前は、日本語でも英語でもよい）、<c>from</c>・<c>until</c>（時刻。until はちょうどを含まない）、
/// <c>before</c>（この番号より前。続きを読む）。読めない値なら 400。
/// </summary>
internal static class OperationLogEndpoints
{
    public const int PageSize = 100;

    public static void Map(IEndpointRouteBuilder endpoints, IOperationLog log)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(log);
        endpoints.MapGroup("/identity/user/operations").RequirePage(PermissionName.UserAdmin).MapGet("", async (HttpContext context, CancellationToken token) =>
        {
            var query = context.Request.Query;
            if (!TryTime(query["from"], DateTimeOffset.MinValue, out var from)
                || !TryTime(query["until"], DateTimeOffset.MaxValue, out var until)
                || !TryNumber(query["before"], out var before))
            {
                return Results.BadRequest();
            }

            context.Response.Headers.CacheControl = "no-store";
            var text = ((string?)query["text"] ?? string.Empty).Trim();
            var page = await log.FindAsync(
                new OperationQuery(((string?)query["user"] ?? string.Empty).Trim(), text, from, until, before, PageSize)
                {
                    Operations = text.Length > 0 ? RecordedOperations.NamedInEnglish(text) : [],
                },
                token).ConfigureAwait(false);
            return Results.Ok(new
            {
                operations = page.Entries.Select(entry => new
                {
                    entry.Id, entry.Record.At, user = entry.Record.UserId, operation = LocalizedTextView.From(RecordedOperations.Translate(entry.Record.Operation)), entry.Record.Target, entry.Record.Detail, entry.Record.Succeeded, entry.Record.Result,
                }),
                page.HasMore,
            });
        });
    }

    private static bool TryTime(string? written, DateTimeOffset missing, out DateTimeOffset time)
    {
        time = missing;
        return string.IsNullOrEmpty(written) || DateTimeOffset.TryParse(written, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out time);
    }

    private static bool TryNumber(string? written, out long number)
    {
        number = long.MaxValue;
        return string.IsNullOrEmpty(written) || long.TryParse(written, NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }
}
