using FlowHub.Identity.Contracts;
using FlowHub.Dispatching.Contracts;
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
///   受け渡しパネルが使えないときは <c>panelUnavailable</c>、そのローダーとの搬送がまだ終わっていないので変えられないときは <c>transferInProgress</c>。
/// - レシピ：<c>POST /configuration/recipes</c>（<c>{ "id", "steps": [[{ "serialNumber", "deviceData" }]] }</c>）、
///   <c>/configuration/recipes/{id}/edit</c>（<c>{ "steps" }</c>）、<c>/configuration/recipes/{id}/delete</c>。
///   合わないところがあれば <c>{ "result": "recipeInvalid", "problems": [{ "kind", "step", "serialNumber", "to" }] }</c>
///   （kind は <c>notHandlingWorks</c>、<c>kindsDiffer</c>、<c>formsDisconnected</c>）。
/// - ワークを運ぶキャリアの種類：<c>POST /configuration/work-carriers/{form}</c>（form は <c>framed</c> か <c>bare</c>。<c>{ "carrier" }</c>）。権限は、装置のワークの設定の変更。
/// - 入庫の指定をするもと：<c>POST /configuration/work-designation-source</c>（<c>{ "source": "screen" | "upstream" }</c>）。権限は、レシピの変更。
///   上位とつながないインテグレーテッドで <c>upstream</c> にしようとしたら <c>noHostLink</c>（何も変えていない）。
/// - 装置のワークの設定は、レシピで使っていて外せない・つながらなくなる形には変えられないとき <c>inUse</c>。
/// - ローダーと装置を使うワーク（いる、戻る予定、行く予定）があって、ローダーを消せない・形を変えられない、装置のワークの設定を外せない・形を変えられないとき <c>usedByWorks</c>
///   （受け渡しパネルと、置ける数・持てる数は変えられる）。
/// - 名前が空、形が違う、持てる数が 1 未満、工程や装置がない：400（何も変えていない）。
/// 構成の画面の閲覧と、操作ごとのパーミッションと CSRF トークンが必要。
/// </remarks>
internal static partial class WorkSettingsEndpoints
{
    /// <param name="transferPanels">公開中のマップの受け渡しパネル（特殊消耗品受け渡しパネルを含む）を読む。</param>
    /// <param name="hostRoleOnScreen">
    /// 上位の役割の設定（レシピ、入庫の指定をするもと）を、画面から変えさせるか。上位と連携していれば（スタンダード・コネクテッド）、断って <c>hostRole</c> を返す（何も変えていない）。
    /// このシステムが持つ設定（サイズ、フレームの種類、装置のワークの設定、ローダー、キャリアの種類）は、どちらでも変えられる。
    /// </param>
    /// <param name="upstreamDesignation">
    /// 入庫の指定をするもとに「上位」を選べるか。上位とつながないインテグレーテッドでは、「上位」にするのを断って <c>noHostLink</c> を返す（何も変えていない。「画面」にはできる）。
    /// </param>
    public static void MapWorkSettingsEndpoints(
        this IEndpointRouteBuilder endpoints, IWorkSettings works, Func<IReadOnlySet<PanelId>> transferPanels, ILogger logger, SettingsRevisions revisions, bool hostRoleOnScreen, UpstreamDesignationChoice upstreamDesignation)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(works);
        ArgumentNullException.ThrowIfNull(transferPanels);
        ArgumentNullException.ThrowIfNull(logger);

        var commands = endpoints.MapGroup("/configuration").RequirePage(PermissionName.ViewConsumableConfig).RequireRevision(revisions);

        commands.MapGroup("").RequireScreenCommand(PermissionName.WorkSizeAdd).MapPost("/work-sizes", (NameBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークのサイズの追加", body.Id ?? "", () => works.AddSizeAsync(new WorkSizeId(body.Id ?? ""), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.WorkSizeDelete).MapPost("/work-sizes/{id}/delete", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークのサイズの削除", id, () => works.DeleteSizeAsync(new WorkSizeId(id), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.FrameTypeAdd).MapPost("/frame-types", (NameBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "フレームの種類の追加", body.Id ?? "", () => works.AddFrameTypeAsync(new FrameTypeId(body.Id ?? ""), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.FrameTypeDelete).MapPost("/frame-types/{id}/delete", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "フレームの種類の削除", id, () => works.DeleteFrameTypeAsync(new FrameTypeId(id), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.DeviceWorkSettingAdd).MapPost("/device-work-settings", (DeviceWorkBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "装置のワークの設定の追加", body.SerialNumber ?? "", () => works.AddDeviceSettingAsync(ToSetting(body.SerialNumber, body), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.DeviceWorkSettingEdit).MapPost("/device-work-settings/{id}/edit", (string id, DeviceWorkBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "装置のワークの設定の変更", id, () => works.UpdateDeviceSettingAsync(ToSetting(id, body), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.DeviceWorkSettingDelete).MapPost("/device-work-settings/{id}/delete", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "装置のワークの設定の削除", id, () => works.RemoveDeviceSettingAsync(new DeviceSerialNumber(id), cancellationToken)));

        // ワークを運ぶキャリアの種類は、装置のワークの設定の変更の権限で決める（プレートを運ぶキャリアの種類と同じ考え方）
        commands.MapGroup("").RequireScreenCommand(PermissionName.DeviceWorkSettingEdit).MapPost("/work-carriers/{form}", (string form, CarrierBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ワークを運ぶキャリアの種類の設定", form, () =>
                works.SetCarrierAsync(ToForm(form, "ワークの形"), new CarrierTypeId(string.IsNullOrWhiteSpace(body.Carrier) ? throw new ArgumentException("キャリアの種類を入れてください。", nameof(body)) : body.Carrier.Trim()), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.LoaderAdd).MapPost("/loaders", (LoaderBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ローダーの追加", body.SerialNumber ?? "", () =>
                works.AddLoaderAsync(ToLoader(body.SerialNumber, body), ToLoaderSetting(body), transferPanels(), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.LoaderEdit).MapPost("/loaders/{id}/edit", (string id, LoaderBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ローダーの変更", id, () =>
                works.UpdateLoaderAsync(ToLoader(id, body), ToLoaderSetting(body), transferPanels(), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.LoaderDelete).MapPost("/loaders/{id}/delete", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "ローダーの削除", id, () => works.RemoveLoaderAsync(new LoaderSerialNumber(id), cancellationToken)));

        // 入庫の指定をするもと（画面か上位システムか）は、レシピの変更の権限で決める（2026-12-09 に推奨で決定）
        commands.MapGroup("").RequireScreenCommand(PermissionName.RecipeEdit).MapPost("/work-designation-source", (DesignationSourceBody body, CancellationToken cancellationToken) =>
            !hostRoleOnScreen ? RefuseHostRole(logger, "入庫の指定をするもとの設定", body.Source ?? "")
            : (body.Source, upstreamDesignation) is ("upstream", UpstreamDesignationChoice.NoHostLink) ? Refused(logger, "入庫の指定をするもとの設定", body.Source, NoHostLink)
            : RunAsync(logger, "入庫の指定をするもとの設定", body.Source ?? "", () => works.SetDesignationSourceAsync(
                body.Source switch
                {
                    "screen" => DesignationSource.Screen,
                    "upstream" => DesignationSource.Upstream,
                    _ => throw new ArgumentException($"入庫の指定をするもとは screen か upstream で指定してください（{body.Source}）。", nameof(body)),
                },
                cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.RecipeAdd).MapPost("/recipes", (RecipeBody body, CancellationToken cancellationToken) =>
            !hostRoleOnScreen ? RefuseHostRole(logger, "レシピの追加", body.Id ?? "") : RunRecipeAsync(logger, "レシピの追加", body.Id ?? "", () => works.AddRecipeAsync(ToRecipe(body.Id, body), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.RecipeEdit).MapPost("/recipes/{id}/edit", (string id, RecipeBody body, CancellationToken cancellationToken) =>
            !hostRoleOnScreen ? RefuseHostRole(logger, "レシピの変更", id) : RunRecipeAsync(logger, "レシピの変更", id, () => works.UpdateRecipeAsync(ToRecipe(id, body), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.RecipeDelete).MapPost("/recipes/{id}/delete", (string id, CancellationToken cancellationToken) =>
            !hostRoleOnScreen ? RefuseHostRole(logger, "レシピの削除", id) : RunAsync(logger, "レシピの削除", id, () => works.RemoveRecipeAsync(new RecipeId(id), cancellationToken)));
    }

    /// <summary>上位とつながないインテグレーテッドなので、入庫の指定をするもとを「上位」にするのを断ったときの結果。</summary>
    internal const string NoHostLink = "noHostLink";

    /// <summary>上位と連携しているので、上位の役割の設定を変えるのを断る（何も変えていない。docs/domain/host-link.md「上位と連携するときの画面」）。</summary>
    private static Task<IResult> RefuseHostRole(ILogger logger, string operation, string target) => Refused(logger, operation, target, WorkEndpoints.HostRole);

    /// <summary>業務の上で断る（何も変えていない）。結果は <c>{ "result": "…" }</c>。</summary>
    private static Task<IResult> Refused(ILogger logger, string operation, string target, string result)
    {
        LogDone(logger, operation, target, result);
        return Task.FromResult(Results.Json(new OperationResponse(result)));
    }

    /// <summary>画面から届いたレシピにする。工程や装置がない、名前が空なら頼みの誤り（400）。</summary>
    private static Recipe ToRecipe(string? id, RecipeBody body) =>
        new(
            new RecipeId(id ?? ""),
            [.. (body.Steps ?? throw new ArgumentException("工程を指定してください。", nameof(body)))
                .Select(step => new RecipeStep([.. (step ?? []).Select(d => new RecipeStepDevice(new DeviceSerialNumber(d.SerialNumber ?? ""), new DeviceDataName(d.DeviceData ?? "")))]))]);

    private static async Task<IResult> RunRecipeAsync(ILogger logger, string operation, string target, Func<Task<RecipeSaveResult>> action)
    {
        try
        {
            var saved = await action().ConfigureAwait(false);
            var result = saved.Change switch
            {
                RecipeChange.Saved => "saved",
                RecipeChange.AlreadyRegistered => "alreadyRegistered",
                RecipeChange.NotFound => "notFound",
                RecipeChange.Invalid => "recipeInvalid",
                var other => throw new InvalidOperationException($"知らない結果です：{other}"),
            };
            LogDone(logger, operation, target, result);
            return Results.Json(new RecipeResponse(result, [.. saved.Problems.Select(ProblemWire.From)]));
        }
        catch (ArgumentException exception)
        {
            LogRefused(logger, operation, target, exception.Message);
            return Results.BadRequest(new OperationResponse("invalid"));
        }
    }

    private sealed record RecipeBody(string? Id, IReadOnlyList<IReadOnlyList<RecipeDeviceBody>?>? Steps);

    private sealed record RecipeDeviceBody(string? SerialNumber, string? DeviceData);

    private sealed record RecipeResponse(string Result, IReadOnlyList<ProblemWire> Problems) : IOperationOutcome;

    /// <summary>レシピの合わないところ。to は、形がつながらないときの、この工程の装置。</summary>
    private sealed record ProblemWire(string Kind, int Step, string? SerialNumber, string? To)
    {
        public static ProblemWire From(RecipeProblem problem) => problem switch
        {
            DeviceNotHandlingWorks p => new ProblemWire("notHandlingWorks", p.Step, p.Device.Value, null),
            DeviceKindsDiffer p => new ProblemWire("kindsDiffer", p.Step, null, null),
            FormsDisconnected p => new ProblemWire("formsDisconnected", p.Step, p.From.Value, p.To.Value),
            _ => throw new InvalidOperationException($"知らない、レシピの合わないところです（{problem}）。"),
        };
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
                WorkSettingChangeResult.InUse => "inUse",
                WorkSettingChangeResult.UsedByWorks => "usedByWorks",
                WorkSettingChangeResult.TransferInProgress => "transferInProgress",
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

    private sealed record CarrierBody(string? Carrier);

    private sealed record DesignationSourceBody(string? Source);

    private sealed record OperationResponse(string Result) : IOperationOutcome;

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）の結果：{Result}")]
    private static partial void LogDone(ILogger logger, string operation, string target, string result);

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）を受け付けませんでした：{Reason}")]
    private static partial void LogRefused(ILogger logger, string operation, string target, string reason);
}
