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
///   結果は <c>designated</c>、<c>notFound</c>、<c>alreadyDesignated</c>、<c>recipeNotFound</c>、<c>sizeNotFound</c>、<c>inputFormMismatch</c>、<c>outputFormMismatch</c>、<c>designatedByUpstream</c>（上位システムが指定する現場）、
///   <c>entrySourceNotLoader</c>（入庫のもとがローダーでないワーク。出庫先が決まらない）。
/// - 優先度の変更：<c>POST /works/{id}/priority</c>（<c>{ "priority" }</c>）。<c>saved</c>、<c>notFound</c>、<c>notDesignated</c>。
/// - 仮の ID を直す：<c>POST /works/{id}/rename</c>（<c>{ "id" }</c>）。<c>saved</c>、<c>notFound</c>、<c>notTemporary</c>、<c>alreadyRegistered</c>。
/// - 取り除いた：<c>POST /works/{id}/remove</c>。<c>saved</c>、<c>notFound</c>。
/// - 所在の手直し：<c>POST /works/{id}/location</c>（<c>{ "kind": "loader" | "device", "serialNumber", "phase": "processing" | "finished", "completedSteps" }</c>。phase は装置のときだけ）。
///   <c>corrected</c>、<c>notFound</c>、<c>notAbnormal</c>、<c>notDesignated</c>、<c>placeNotConfigured</c>、<c>stepsOutOfRange</c>、<c>doesNotFitRecipe</c>。パーミッションは手直し。
///   ワークの搬送が上位と連携しているとき（スタンダード・コネクテッド）は、所在だけを直す（<c>{ "kind": "loader" | "device", "serialNumber" }</c>。レシピを持たないので、phase と completedSteps は受け付けず、添えてあれば 400）。
///   結果は <c>corrected</c>、<c>notFound</c>、<c>notAbnormal</c>、<c>placeNotConfigured</c>。装置の上は「加工中」として持つ。所在の変化は、上位へ報告する。
/// - 加工のリクエストの出し直し：<c>POST /works/{id}/retry-processing</c>。<c>accepted</c>、<c>refused</c>、<c>noReply</c>、<c>notFound</c>、<c>notNeedsCheck</c>。
/// - ワークの搬送が上位と連携しているとき（スタンダード・コネクテッド）は、上位の役割の操作（指定、優先度の変更、加工のリクエストの出し直し）を断り、<c>leftToHost</c> を返す（何も変えていない）。
///   現場の操作（仮の ID を直す、取り除いた、所在の手直し）は受ける。
/// - 名前が空、優先度が 1 未満：400（何も変えていない）。ワークの閲覧と、操作ごとのパーミッションと CSRF トークンが必要。
/// </remarks>
internal static partial class WorkEndpoints
{
    /// <param name="hostRoleOnScreen">上位の役割の操作（指定、優先度の変更、加工のリクエストの出し直し）を、画面から受けるか（上位と連携していれば、受けない）。</param>
    /// <param name="designate">
    /// 画面からの入庫の指定を受ける口（インテグレーテッドで上位とつないでいるときは、入庫の指定をするもとと、上位との通信の様子で、受けるか断るかが決まる。
    /// 指定したことは、上位へ報告する。docs/domain/host-link.md「画面からの指定と、入庫の指定をするもと」）。
    /// </param>
    public static void MapWorkEndpoints(
        this IEndpointRouteBuilder endpoints,
        IWorkLedger ledger,
        IWorkTransfers transfers,
        ILogger logger,
        bool hostRoleOnScreen,
        Func<WorkId, RecipeId, WorkSizeId, WorkPriority, CancellationToken, Task<DesignationResult>> designate)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(transfers);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(designate);

        var commands = endpoints.MapGroup("/works").RequirePage(PermissionName.ViewWorks);

        commands.MapGroup("").RequireScreenCommand(PermissionName.WorkDesignate).MapPost("/{id}/designate", (string id, DesignationBody body, CancellationToken cancellationToken) =>
            RunHostRoleAsync(hostRoleOnScreen, logger, "ワークの入庫の指定", id, async () => await designate(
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
                DesignationResult.EntrySourceNotLoader => "entrySourceNotLoader",
                DesignationResult.DesignatedOnScreen => throw new InvalidOperationException("画面からの指定を、上位システムの側からの指定として断りました（入庫の指定をするもとが、判断のあとに変わった）。"),
                var other => throw new InvalidOperationException($"知らない結果です：{other}"),
            }));

        commands.MapGroup("").RequireScreenCommand(PermissionName.WorkPriority).MapPost("/{id}/priority", (string id, PriorityBody body, CancellationToken cancellationToken) =>
            RunHostRoleAsync(hostRoleOnScreen, logger, "ワークの優先度の変更", id, async () => Text(await ledger.ChangePriorityAsync(new WorkId(id), PriorityOf(body.Priority), cancellationToken).ConfigureAwait(false))));

        commands.MapGroup("").RequireScreenCommand(PermissionName.WorkCorrect).MapPost("/{id}/rename", (string id, RenameBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークの仮の ID を直す", id, async () => Text(await ledger.ReplaceTemporaryIdAsync(new WorkId(id), new WorkId(body.Id ?? ""), cancellationToken).ConfigureAwait(false))));

        commands.MapGroup("").RequireScreenCommand(PermissionName.WorkCorrect).MapPost("/{id}/remove", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークを取り除いた", id, async () => Text(await ledger.RemoveAsync(new WorkId(id), cancellationToken).ConfigureAwait(false))));

        // 上位の頼みで運ぶ（上位と連携している）ときは、所在だけを直す（レシピを持たないので、加工の段階と終わった工程の数は持たせない）
        commands.MapGroup("").RequireScreenCommand(PermissionName.WorkCorrect).MapPost("/{id}/location", (string id, LocationBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークの所在の手直し", id, async () => await (hostRoleOnScreen
                ? ledger.CorrectLocationAsync(new WorkId(id), LocationOf(body), body.CompletedSteps ?? throw new ArgumentException("終わった工程の数を指定してください。", nameof(body)), cancellationToken)
                : ledger.CorrectPlaceAsync(new WorkId(id), PlaceOf(body), cancellationToken)).ConfigureAwait(false) switch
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
            RunHostRoleAsync(hostRoleOnScreen, logger, "加工のリクエストの出し直し", id, async () => await transfers.RetryProcessingAsync(new WorkId(id), cancellationToken).ConfigureAwait(false) switch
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

    /// <summary>
    /// 上位の頼みで運ぶワークの、直す所在（ローダーか装置だけ）。加工の段階と終わった工程の数は、意味がないので受け付けない
    /// （添えてあれば、頼みの誤りにする。レシピのある現場の画面の頼みを、黙って読み替えないため）。
    /// </summary>
    private static WorkAcceptor PlaceOf(LocationBody body) => (body.Kind, body.Phase, body.CompletedSteps) switch
    {
        ("loader", null, null) => WorkAcceptor.Loader(new LoaderSerialNumber(body.SerialNumber ?? "")),
        ("device", null, null) => WorkAcceptor.Device(new DeviceSerialNumber(body.SerialNumber ?? "")),
        _ => throw new ArgumentException($"上位と連携しているときの所在は、loader か device だけで指定してください（{body.Kind}、{body.Phase}、{body.CompletedSteps}）。", nameof(body)),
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

    /// <summary>上位と連携しているときの、上位の役割の操作の結果（断った。何も変えていない）。</summary>
    internal const string LeftToHost = "leftToHost";

    /// <summary>上位の役割の操作。上位と連携していれば、頼みの中身を見ずに断る（docs/domain/host-link.md「上位と連携するときの画面」）。</summary>
    private static Task<IResult> RunHostRoleAsync(bool hostRoleOnScreen, ILogger logger, string operation, string target, Func<Task<string>> action)
    {
        if (hostRoleOnScreen)
        {
            return RunAsync(logger, operation, target, action);
        }

        LogDone(logger, operation, target, LeftToHost);
        return Task.FromResult(Results.Json(new OperationResponse(LeftToHost)));
    }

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
