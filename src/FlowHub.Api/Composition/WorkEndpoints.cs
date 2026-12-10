using FlowHub.Identity.Contracts;
using FlowHub.Equipment.Contracts;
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
///   結果は <c>designated</c>、<c>notFound</c>、<c>alreadyDesignated</c>、<c>recipeNotFound</c>、<c>sizeNotFound</c>、<c>inputFormMismatch</c>、<c>outputFormMismatch</c>、<c>designatedByUpstream</c>（上位システムが指定する現場）。
/// - 優先度の変更：<c>POST /works/{id}/priority</c>（<c>{ "priority" }</c>）。<c>saved</c>、<c>notFound</c>、<c>notDesignated</c>。
/// - 仮の ID を直す：<c>POST /works/{id}/rename</c>（<c>{ "id" }</c>）。<c>saved</c>、<c>notFound</c>、<c>notTemporary</c>、<c>alreadyRegistered</c>。
/// - 取り除いた：<c>POST /works/{id}/remove</c>。<c>saved</c>、<c>notFound</c>。
/// - 所在の手直し：<c>POST /works/{id}/location</c>（<c>{ "kind": "loader" | "device", "serialNumber", "phase": "processing" | "finished", "completedSteps" }</c>。phase は装置のときだけ）。
///   <c>corrected</c>、<c>notFound</c>、<c>notAbnormal</c>、<c>notDesignated</c>、<c>placeNotConfigured</c>、<c>stepsOutOfRange</c>、<c>doesNotFitRecipe</c>。パーミッションは手直し。
/// - 加工のリクエストの出し直し：<c>POST /works/{id}/retry-processing</c>。<c>accepted</c>、<c>refused</c>、<c>noReply</c>、<c>notFound</c>、<c>notNeedsCheck</c>。
/// - 名前が空、優先度が 1 未満：400（何も変えていない）。ワークの閲覧と、操作ごとのパーミッションと CSRF トークンが必要。
/// </remarks>
internal static partial class WorkEndpoints
{
    public static void MapWorkEndpoints(this IEndpointRouteBuilder endpoints, IWorkLedger ledger, IWorkTransfers transfers, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(transfers);
        ArgumentNullException.ThrowIfNull(logger);

        var commands = endpoints.MapGroup("/works").RequirePage(PermissionName.ViewWorks);

        commands.MapGroup("").RequireScreenCommand(PermissionName.WorkDesignate).MapPost("/{id}/designate", (string id, DesignationBody body, CancellationToken cancellationToken) =>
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
                DesignationResult.DesignatedByUpstream => "designatedByUpstream",
                var other => throw new InvalidOperationException($"知らない結果です：{other}"),
            }));

        commands.MapGroup("").RequireScreenCommand(PermissionName.WorkPriority).MapPost("/{id}/priority", (string id, PriorityBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークの優先度の変更", id, async () => Text(await ledger.ChangePriorityAsync(new WorkId(id), PriorityOf(body.Priority), cancellationToken).ConfigureAwait(false))));

        commands.MapGroup("").RequireScreenCommand(PermissionName.WorkCorrect).MapPost("/{id}/rename", (string id, RenameBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークの仮の ID を直す", id, async () => Text(await ledger.ReplaceTemporaryIdAsync(new WorkId(id), new WorkId(body.Id ?? ""), cancellationToken).ConfigureAwait(false))));

        commands.MapGroup("").RequireScreenCommand(PermissionName.WorkCorrect).MapPost("/{id}/remove", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークを取り除いた", id, async () => Text(await ledger.RemoveAsync(new WorkId(id), cancellationToken).ConfigureAwait(false))));

        commands.MapGroup("").RequireScreenCommand(PermissionName.WorkCorrect).MapPost("/{id}/location", (string id, LocationBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークの所在の手直し", id, async () => await ledger.CorrectLocationAsync(
                new WorkId(id), LocationOf(body), body.CompletedSteps ?? throw new ArgumentException("終わった工程の数を指定してください。", nameof(body)), cancellationToken).ConfigureAwait(false) switch
            {
                LocationCorrectionResult.Corrected => "corrected",
                LocationCorrectionResult.WorkNotFound => "notFound",
                LocationCorrectionResult.NotAbnormal => "notAbnormal",
                LocationCorrectionResult.NotDesignated => "notDesignated",
                LocationCorrectionResult.PlaceNotConfigured => "placeNotConfigured",
                LocationCorrectionResult.StepsOutOfRange => "stepsOutOfRange",
                LocationCorrectionResult.DoesNotFitRecipe => "doesNotFitRecipe",
                var other => throw new InvalidOperationException($"知らない結果です：{other}"),
            }));

        commands.MapGroup("").RequireScreenCommand(PermissionName.WorkProcessingRetry).MapPost("/{id}/retry-processing", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "加工のリクエストの出し直し", id, async () => await transfers.RetryProcessingAsync(new WorkId(id), cancellationToken).ConfigureAwait(false) switch
            {
                ProcessingRetryResult.Accepted => "accepted",
                ProcessingRetryResult.Refused => "refused",
                ProcessingRetryResult.NoReply => "noReply",
                ProcessingRetryResult.WorkNotFound => "notFound",
                ProcessingRetryResult.NotNeedsCheck => "notNeedsCheck",
                var other => throw new InvalidOperationException($"知らない結果です：{other}"),
            }));
    }

    /// <summary>画面から届いた所在にする。種類や段階が違う、シリアルナンバーが空なら頼みの誤り（400）。</summary>
    private static WorkLocation LocationOf(LocationBody body) => (body.Kind, body.Phase) switch
    {
        ("loader", _) => new OnLoader(new LoaderSerialNumber(body.SerialNumber ?? "")),
        ("device", "processing") => new OnDevice(new DeviceSerialNumber(body.SerialNumber ?? ""), DeviceWorkPhase.Processing),
        ("device", "finished") => new OnDevice(new DeviceSerialNumber(body.SerialNumber ?? ""), DeviceWorkPhase.Finished),
        _ => throw new ArgumentException($"所在は loader か、device と processing・finished で指定してください（{body.Kind}、{body.Phase}）。", nameof(body)),
    };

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

    private sealed record LocationBody(string? Kind, string? SerialNumber, string? Phase, int? CompletedSteps);

    private sealed record OperationResponse(string Result);

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）の結果：{Result}")]
    private static partial void LogDone(ILogger logger, string operation, string target, string result);

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）を受け付けませんでした：{Reason}")]
    private static partial void LogRefused(ILogger logger, string operation, string target, string reason);
}
