using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Identity.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 画面から、消耗品の入れ物（プレート）の現場の操作をする HTTP の窓口（消耗品のスタンダード。「消耗品の検索と手入力」の画面の入れ物の一覧）。
/// </summary>
/// <remarks>
/// - 所在を直す：<c>POST /consumables/containers/{id}/location</c>（<c>{ "kind": "station" | "device", "serialNumber" }</c>）。
///   結果は <c>corrected</c>、<c>notFound</c>、<c>notCorrectable</c>（所在不明か AGV の中でない）、<c>placeNotRegistered</c>（直す先が登録にない）。所在の変化は、上位へ報告する。
/// - 取り除いた：<c>POST /consumables/containers/{id}/remove</c>。<c>saved</c>、<c>notFound</c>。所在の変化（外へ出た）は、上位へ報告し、積む前の搬送は取りやめる。
/// - 種類が違う、シリアルナンバーが空：400（何も変えていない）。消耗品の閲覧と、手直しのパーミッション（消耗品の手直しと同じ）と CSRF トークンが必要。
/// </remarks>
internal static partial class ContainerEndpoints
{
    public static void MapContainerEndpoints(this IEndpointRouteBuilder endpoints, IContainerLedger ledger, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(logger);

        var commands = endpoints.MapGroup("/consumables/containers/{id}").RequirePage(PermissionName.ViewConsumables).RequireScreenCommand(PermissionName.ConsumableCorrect);

        commands.MapPost("/location", (string id, LocationBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "入れ物の所在の手直し", id, async () => await ledger.CorrectPlaceAsync(new ContainerId(id), PlaceOf(body), cancellationToken).ConfigureAwait(false) switch
            {
                ContainerCorrectionResult.Corrected => "corrected",
                ContainerCorrectionResult.NotFound => "notFound",
                ContainerCorrectionResult.NotCorrectable => "notCorrectable",
                ContainerCorrectionResult.PlaceNotRegistered => "placeNotRegistered",
                var other => throw new InvalidOperationException($"知らない結果です：{other}"),
            }));

        commands.MapPost("/remove", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "入れ物を取り除いた", id, async () => await ledger.RemoveAsync(new ContainerId(id), cancellationToken).ConfigureAwait(false) switch
            {
                ContainerChangeResult.Saved => "saved",
                ContainerChangeResult.NotFound => "notFound",
                var other => throw new InvalidOperationException($"知らない結果です：{other}"),
            }));
    }

    /// <summary>画面から届いた、直す所在（ステーションか装置）。種類が違う、シリアルナンバーが空なら頼みの誤り（400）。</summary>
    private static ContainerPlace PlaceOf(LocationBody body) => body.Kind switch
    {
        "station" => ContainerPlace.Station(new StationSerialNumber(body.SerialNumber ?? "")),
        "device" => ContainerPlace.Device(new DeviceSerialNumber(body.SerialNumber ?? "")),
        _ => throw new ArgumentException($"入れ物の所在は、station か device で指定してください（{body.Kind}）。", nameof(body)),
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
            // 頼みの形が正しくない（ID やシリアルナンバーが空、知らない種類）。値を作れないので、入れ物の記録には届いておらず、何も変えていない
            LogRefused(logger, operation, target, exception.Message);
            return Results.BadRequest(new OperationResponse("invalid"));
        }
    }

    private sealed record LocationBody(string? Kind, string? SerialNumber);

    private sealed record OperationResponse(string Result);

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）の結果：{Result}")]
    private static partial void LogDone(ILogger logger, string operation, string target, string result);

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）を受け付けませんでした：{Reason}")]
    private static partial void LogRefused(ILogger logger, string operation, string target, string reason);
}
