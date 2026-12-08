using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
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
/// - 装置のワークの設定：<c>POST /configuration/device-work-settings</c>（<c>{ "serialNumber", "input", "output", "capacity" }</c>）、
///   <c>/configuration/device-work-settings/{serialNumber}/edit</c>（<c>{ "input", "output", "capacity" }</c>）、<c>/configuration/device-work-settings/{serialNumber}/delete</c>。
///   形は <c>framed</c>（フレームに載っている）か <c>bare</c>（そのまま）。装置が装置の登録にないときも <c>notFound</c>。
/// - ローダー：<c>POST /configuration/loaders</c>（<c>{ "serialNumber", "panel", "input", "output", "capacity" }</c>）、
///   <c>/configuration/loaders/{serialNumber}/edit</c>（<c>{ "panel", "input", "output", "capacity" }</c>）、<c>/configuration/loaders/{serialNumber}/delete</c>。
///   受け渡しパネルが使えないときは <c>panelUnavailable</c>。
/// - 名前が空、形が違う、持てる数が 1 未満：400（何も変えていない）。
/// 構成の画面の閲覧と、操作ごとのパーミッションと CSRF トークンが必要。
/// </remarks>
internal static partial class WorkSettingsEndpoints
{
    /// <param name="transferPanels">公開中のマップの受け渡しパネル（特殊消耗品受け渡しパネルを含む）を読む。</param>
    public static void MapWorkSettingsEndpoints(this IEndpointRouteBuilder endpoints, IWorkSettings works, Func<IReadOnlySet<PanelId>> transferPanels, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(works);
        ArgumentNullException.ThrowIfNull(transferPanels);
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

        commands.MapGroup("").RequireScreenCommand("deviceWorkSettingAdd").MapPost("/device-work-settings", (DeviceWorkBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "装置のワークの設定の追加", body.SerialNumber ?? "", () => works.AddDeviceSettingAsync(ToSetting(body.SerialNumber, body), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand("deviceWorkSettingEdit").MapPost("/device-work-settings/{id}/edit", (string id, DeviceWorkBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "装置のワークの設定の変更", id, () => works.UpdateDeviceSettingAsync(ToSetting(id, body), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand("deviceWorkSettingDelete").MapPost("/device-work-settings/{id}/delete", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "装置のワークの設定の削除", id, () => works.RemoveDeviceSettingAsync(new DeviceSerialNumber(id), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand("loaderAdd").MapPost("/loaders", (LoaderBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ローダーの追加", body.SerialNumber ?? "", () =>
                works.AddLoaderAsync(ToLoader(body.SerialNumber, body), ToLoaderSetting(body), transferPanels(), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand("loaderEdit").MapPost("/loaders/{id}/edit", (string id, LoaderBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ローダーの変更", id, () =>
                works.UpdateLoaderAsync(ToLoader(id, body), ToLoaderSetting(body), transferPanels(), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand("loaderDelete").MapPost("/loaders/{id}/delete", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "ローダーの削除", id, () => works.RemoveLoaderAsync(new LoaderSerialNumber(id), cancellationToken)));
    }

    private static LoaderRegistration ToLoader(string? id, LoaderBody body) =>
        new(new LoaderSerialNumber(id ?? ""), new PanelId(string.IsNullOrWhiteSpace(body.Panel) ? throw new ArgumentException("受け渡しパネルを指定してください。", nameof(body)) : body.Panel));

    private static LoaderWorkSetting ToLoaderSetting(LoaderBody body) =>
        new(ToForm(body.Input, "入庫する形"), ToForm(body.Output, "出庫する形"), body.Capacity ?? 0);

    private sealed record LoaderBody(string? SerialNumber, string? Panel, string? Input, string? Output, int? Capacity);

    /// <summary>画面から届いた装置のワークの設定にする。形が違う、持てる数が 1 未満なら頼みの誤り（400）。</summary>
    private static DeviceWorkSetting ToSetting(string? id, DeviceWorkBody body) =>
        new(new DeviceSerialNumber(id ?? ""), ToForm(body.Input, "受け取る形"), ToForm(body.Output, "出す形"), body.Capacity ?? 0);

    private static WorkForm ToForm(string? form, string what) => form switch
    {
        "framed" => WorkForm.Framed,
        "bare" => WorkForm.Bare,
        _ => throw new ArgumentException($"{what}は framed か bare で指定してください（{form}）。", nameof(form)),
    };

    /// <summary>画面に出す形の名前。</summary>
    internal static string FormText(WorkForm form) => form switch
    {
        WorkForm.Framed => "framed",
        WorkForm.Bare => "bare",
        _ => throw new ArgumentOutOfRangeException(nameof(form), form, "知らないワークの形です。"),
    };

    private sealed record DeviceWorkBody(string? SerialNumber, string? Input, string? Output, int? Capacity);

    private static async Task<IResult> RunAsync(ILogger logger, string operation, string target, Func<Task<WorkSettingChangeResult>> action)
    {
        try
        {
            var result = await action().ConfigureAwait(false) switch
            {
                WorkSettingChangeResult.Saved => "saved",
                WorkSettingChangeResult.AlreadyRegistered => "alreadyRegistered",
                WorkSettingChangeResult.NotFound => "notFound",
                WorkSettingChangeResult.PanelUnavailable => "panelUnavailable",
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
