using FlowHub.Works.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 画面から、入庫したワークに指定し、優先度を変え、手直しする HTTP の窓口（「ワーク」の画面）。
/// </summary>
/// <remarks>
/// - 指定：<c>POST /works/{id}/designate</c>（<c>{ "recipe", "size", "priority" }</c>。priority は 1 以上の整数か、なしで順位なし）。
///   結果は <c>designated</c>、<c>notFound</c>、<c>alreadyDesignated</c>、<c>recipeNotFound</c>、<c>sizeNotFound</c>、<c>inputFormMismatch</c>、<c>outputFormMismatch</c>。
/// - 優先度の変更：<c>POST /works/{id}/priority</c>（<c>{ "priority" }</c>）。<c>saved</c>、<c>notFound</c>、<c>notDesignated</c>。
/// - 仮の ID を直す：<c>POST /works/{id}/rename</c>（<c>{ "id" }</c>）。<c>saved</c>、<c>notFound</c>、<c>notTemporary</c>、<c>alreadyRegistered</c>。
/// - 取り除いた：<c>POST /works/{id}/remove</c>。<c>saved</c>、<c>notFound</c>。
/// - 名前が空、優先度が 1 未満：400（何も変えていない）。ワークの閲覧と、操作ごとのパーミッションと CSRF トークンが必要。
/// </remarks>
internal static partial class WorkEndpoints
{
    public static void MapWorkEndpoints(this IEndpointRouteBuilder endpoints, IWorkLedger ledger, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(logger);

        var commands = endpoints.MapGroup("/works").RequirePage("viewWorks");

        commands.MapGroup("").RequireScreenCommand("workDesignate").MapPost("/{id}/designate", (string id, DesignationBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークの入庫の指定", id, async () => await ledger.DesignateAsync(
                new WorkId(id), new RecipeId(body.Recipe ?? ""), new WorkSizeId(body.Size ?? ""), PriorityOf(body.Priority), cancellationToken).ConfigureAwait(false) switch
            {
                DesignationResult.Designated => "designated",
                DesignationResult.WorkNotFound => "notFound",
                DesignationResult.AlreadyDesignated => "alreadyDesignated",
                DesignationResult.RecipeNotFound => "recipeNotFound",
                DesignationResult.SizeNotFound => "sizeNotFound",
                DesignationResult.InputFormMismatch => "inputFormMismatch",
                DesignationResult.OutputFormMismatch => "outputFormMismatch",
                var other => throw new InvalidOperationException($"知らない結果です：{other}"),
            }));

        commands.MapGroup("").RequireScreenCommand("workPriority").MapPost("/{id}/priority", (string id, PriorityBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークの優先度の変更", id, async () => Text(await ledger.ChangePriorityAsync(new WorkId(id), PriorityOf(body.Priority), cancellationToken).ConfigureAwait(false))));

        commands.MapGroup("").RequireScreenCommand("workCorrect").MapPost("/{id}/rename", (string id, RenameBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークの仮の ID を直す", id, async () => Text(await ledger.ReplaceTemporaryIdAsync(new WorkId(id), new WorkId(body.Id ?? ""), cancellationToken).ConfigureAwait(false))));

        commands.MapGroup("").RequireScreenCommand("workCorrect").MapPost("/{id}/remove", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークを取り除いた", id, async () => Text(await ledger.RemoveAsync(new WorkId(id), cancellationToken).ConfigureAwait(false))));
    }

    private static WorkPriority PriorityOf(int? priority) => priority is { } rank ? WorkPriority.Rank(rank) : WorkPriority.None;

    private static string Text(WorkChangeResult result) => result switch
    {
        WorkChangeResult.Saved => "saved",
        WorkChangeResult.NotFound => "notFound",
        WorkChangeResult.NotDesignated => "notDesignated",
        WorkChangeResult.AlreadyRegistered => "alreadyRegistered",
        WorkChangeResult.NotTemporary => "notTemporary",
        _ => throw new InvalidOperationException($"知らない結果です：{result}"),
    };

    private static async Task<IResult> RunAsync(ILogger logger, string operation, string target, Func<Task<string>> action)
    {
        try
        {
            var result = await action().ConfigureAwait(false);
            LogDone(logger, operation, target, result);
            return Results.Json(new OperationResponse(result));
        }
        catch (ArgumentException exception)
        {
            // 頼みの形が正しくない（名前が空、優先度が 1 未満）。値を作れないので、ワークの記録には届いておらず、何も変えていない
            LogRefused(logger, operation, target, exception.Message);
            return Results.BadRequest(new OperationResponse("invalid"));
        }
    }

    private sealed record DesignationBody(string? Recipe, string? Size, int? Priority);

    private sealed record PriorityBody(int? Priority);

    private sealed record RenameBody(string? Id);

    private sealed record OperationResponse(string Result);

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）の結果：{Result}")]
    private static partial void LogDone(ILogger logger, string operation, string target, string result);

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）を受け付けませんでした：{Reason}")]
    private static partial void LogRefused(ILogger logger, string operation, string target, string reason);
}
