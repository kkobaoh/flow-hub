using FlowHub.Works.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 画面からワークの設定（サイズ、フレームの種類）を加える・消す HTTP の窓口（消耗品の構成の画面のタブ）。
/// </summary>
/// <remarks>
/// 返す形は <c>{ "result": "…" }</c>。<c>saved</c>、<c>alreadyRegistered</c>、<c>notFound</c>。
/// - サイズ：<c>POST /configuration/work-sizes</c>（<c>{ "id" }</c>）、<c>/configuration/work-sizes/{id}/delete</c>。
/// - フレームの種類：<c>POST /configuration/frame-types</c>（<c>{ "id" }</c>）、<c>/configuration/frame-types/{id}/delete</c>。
/// - 名前が空：400（何も変えていない）。
/// 構成の画面の閲覧と、操作ごとのパーミッションと CSRF トークンが必要。
/// </remarks>
internal static partial class WorkSettingsEndpoints
{
    public static void MapWorkSettingsEndpoints(this IEndpointRouteBuilder endpoints, IWorkSettings works, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(works);
        ArgumentNullException.ThrowIfNull(logger);

        var commands = endpoints.MapGroup("/configuration").RequirePage("viewConsumableConfig");

        commands.MapGroup("").RequireScreenCommand("workSizeAdd").MapPost("/work-sizes", (NameBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークのサイズの追加", body.Id ?? "", () => works.AddSizeAsync(new WorkSizeId(body.Id ?? ""), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand("workSizeDelete").MapPost("/work-sizes/{id}/delete", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークのサイズの削除", id, () => works.DeleteSizeAsync(new WorkSizeId(id), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand("frameTypeAdd").MapPost("/frame-types", (NameBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "フレームの種類の追加", body.Id ?? "", () => works.AddFrameTypeAsync(new FrameTypeId(body.Id ?? ""), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand("frameTypeDelete").MapPost("/frame-types/{id}/delete", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "フレームの種類の削除", id, () => works.DeleteFrameTypeAsync(new FrameTypeId(id), cancellationToken)));
    }

    private static async Task<IResult> RunAsync(ILogger logger, string operation, string target, Func<Task<WorkSettingChangeResult>> action)
    {
        try
        {
            var result = await action().ConfigureAwait(false) switch
            {
                WorkSettingChangeResult.Saved => "saved",
                WorkSettingChangeResult.AlreadyRegistered => "alreadyRegistered",
                WorkSettingChangeResult.NotFound => "notFound",
                var other => throw new InvalidOperationException($"知らない結果です：{other}"),
            };
            LogDone(logger, operation, target, result);
            return Results.Json(new OperationResponse(result));
        }
        catch (ArgumentException exception)
        {
            // 頼みの形が正しくない（名前が空）。値を作れないので、ワークの管理には届いておらず、何も変えていない
            LogRefused(logger, operation, target, exception.Message);
            return Results.BadRequest(new OperationResponse("invalid"));
        }
    }

    private sealed record NameBody(string? Id);

    private sealed record OperationResponse(string Result);

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）の結果：{Result}")]
    private static partial void LogDone(ILogger logger, string operation, string target, string result);

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）を受け付けませんでした：{Reason}")]
    private static partial void LogRefused(ILogger logger, string operation, string target, string reason);
}
