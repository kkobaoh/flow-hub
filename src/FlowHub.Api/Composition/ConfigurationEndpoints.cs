using FlowHub.Identity.Contracts;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// 画面から消耗品の構成（加工の種類、消耗品の種類、プレートの種類、品種、入庫の予定）を加える・変える・消す HTTP の窓口（消耗品の構成の画面）。
/// </summary>
/// <remarks>
/// 返す形は <c>{ "result": "…" }</c>。<c>saved</c>、<c>alreadyRegistered</c>、<c>notFound</c>、<c>inUse</c>。
/// - 加工の種類：<c>POST /configuration/process-types</c>（<c>{ "id" }</c>）、<c>/configuration/process-types/{id}/delete</c>。
/// - 消耗品の種類の設定：<c>POST /configuration/kinds/{id}/edit</c>（<c>{ "processType", "plate" }</c> か <c>{ "processType", "carrier", "capacity" }</c>。運び方に合うほう）。
/// - プレートの種類：<c>POST /configuration/plate-types</c>（<c>{ "id", "capacity" }</c>）、<c>/configuration/plate-types/{id}/edit</c>（<c>{ "capacity" }</c>）、<c>/configuration/plate-types/{id}/delete</c>。
/// - プレートを運ぶキャリアの種類：<c>POST /configuration/plate-carrier</c>（<c>{ "carrier" }</c>）。権限はプレートの種類の変更。
/// - 品種：<c>POST /configuration/varieties</c>（<c>{ "id", "kind" }</c>）、<c>/configuration/varieties/{id}/edit</c>（<c>{ "kind" }</c>）、<c>/configuration/varieties/{id}/delete</c>。
/// - 装置：<c>POST /configuration/devices</c>（<c>{ "id", "panel", "slots": [ストッカーごとのスロットの数], "platePlaces" }</c>）、<c>/configuration/devices/{id}/edit</c>（<c>{ "panel", "slots", "platePlaces" }</c>）、<c>/configuration/devices/{id}/delete</c>。
/// - ステーション：<c>POST /configuration/stations</c>（<c>{ "id", "panel", "kinds" }</c>）、<c>/configuration/stations/{id}/edit</c>（<c>{ "panel", "kinds" }</c>）、<c>/configuration/stations/{id}/delete</c>。
///   装置とステーションでは、ほかに <c>panelUnavailable</c>、<c>slotsOccupied</c>、<c>exceedsStockerSetting</c>、
///   <c>transferInProgress</c>（その相手との搬送がまだ終わっていないので、受け渡しパネルを変えられない）。
/// - ステーションの選び方：<c>POST /configuration/station-selection</c>（<c>{ "rule": "nearest" | "oldest" }</c>）。
/// - 入庫の予定：<c>POST /configuration/varieties/{id}/expected-arrivals</c>（<c>{ "consumable" }</c>）、<c>/configuration/expected-arrivals/{consumableId}/delete</c>。
/// - 断ったときは、何も変えていない。頼みの形が正しくない（名前が空、個数が1未満など）：400。
/// 構成の変更権限と CSRF トークンが必要。
/// </remarks>
internal static partial class ConfigurationEndpoints
{
    /// <param name="transferPanels">公開中のマップの受け渡しパネル（特殊消耗品受け渡しパネルを含む）を読む。</param>
    public static void MapConfigurationEndpoints(this IEndpointRouteBuilder endpoints, ConsumablesService consumables, Func<IReadOnlySet<PanelId>> transferPanels, ILogger logger, SettingsRevisions revisions) =>
        endpoints.MapConfigurationEndpoints(consumables, transferPanels, logger, revisions, consumableHostRoleOnScreen: true);

    /// <param name="transferPanels">公開中のマップの受け渡しパネル（特殊消耗品受け渡しパネルを含む）を読む。</param>
    /// <param name="consumableHostRoleOnScreen">
    /// 消耗品の上位の役割の構成（品種、入庫の予定、ステーションの選び方）を、画面から変えさせるか。消耗品のスタンダードでは、上位が持つので、断って <c>hostRole</c> を返す
    /// （何も変えていない。docs/domain/host-link.md「消耗品のスタンダード」の 10）。入れ物を運ぶのに要る構成（加工の種類、消耗品の種類、プレートの種類、
    /// プレートを運ぶキャリアの種類、装置、ステーション）は、どのモードでも変えられる。
    /// </param>
    public static void MapConfigurationEndpoints(
        this IEndpointRouteBuilder endpoints, ConsumablesService consumables, Func<IReadOnlySet<PanelId>> transferPanels, ILogger logger, SettingsRevisions revisions, bool consumableHostRoleOnScreen)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(consumables);
        ArgumentNullException.ThrowIfNull(transferPanels);
        ArgumentNullException.ThrowIfNull(logger);

        var commands = endpoints.MapGroup("/configuration").RequirePage(PermissionName.ViewConsumableConfig).RequireRevision(revisions);
        MapEquipmentEndpoints(commands, consumables, transferPanels, logger, consumableHostRoleOnScreen);

        commands.MapGroup("").RequireScreenCommand(PermissionName.ProcessTypeAdd).MapPost("/process-types", (ProcessTypeBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "加工の種類の追加", body.Id ?? "", () =>
                consumables.AddProcessTypeAsync(new ProcessTypeId(Required(body.Id, "加工の種類")), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.ProcessTypeDelete).MapPost("/process-types/{id}/delete", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "加工の種類の削除", id, () =>
                consumables.DeleteProcessTypeAsync(new ProcessTypeId(Required(id, "加工の種類")), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.KindEdit).MapPost("/kinds/{id}/edit", (string id, KindBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "消耗品の種類の設定", id, () =>
                consumables.UpdateKindAsync(ToKind(id, body), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.PlateTypeAdd).MapPost("/plate-types", (PlateTypeBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "プレートの種類の追加", body.Id ?? "", () =>
                consumables.AddPlateTypeAsync(ToPlateType(body.Id, body), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.PlateTypeEdit).MapPost("/plate-types/{id}/edit", (string id, PlateTypeBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "プレートの種類の変更", id, () =>
                consumables.UpdatePlateTypeAsync(ToPlateType(id, body), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.PlateTypeEdit).MapPost("/plate-carrier", (PlateCarrierBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "プレートを運ぶキャリアの種類の設定", body.Carrier ?? "", () =>
                consumables.SetPlateCarrierAsync(new CarrierTypeId(Required(body.Carrier, "キャリアの種類")), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.PlateTypeDelete).MapPost("/plate-types/{id}/delete", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "プレートの種類の削除", id, () =>
                consumables.DeletePlateTypeAsync(new PlateTypeId(Required(id, "プレートの種類")), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.VarietyAdd).MapPost("/varieties", (VarietyBody body, CancellationToken cancellationToken) =>
            RunHostRoleAsync(consumableHostRoleOnScreen, logger, "品種の追加", body.Id ?? "", () =>
                consumables.AddVarietyAsync(new VarietyId(Required(body.Id, "品種")), ConsumableKind.FromId(Required(body.Kind, "消耗品の種類")), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.VarietyEdit).MapPost("/varieties/{id}/edit", (string id, VarietyBody body, CancellationToken cancellationToken) =>
            RunHostRoleAsync(consumableHostRoleOnScreen, logger, "品種の変更", id, () =>
                consumables.UpdateVarietyAsync(new VarietyId(Required(id, "品種")), ConsumableKind.FromId(Required(body.Kind, "消耗品の種類")), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.VarietyDelete).MapPost("/varieties/{id}/delete", (string id, CancellationToken cancellationToken) =>
            RunHostRoleAsync(consumableHostRoleOnScreen, logger, "品種の削除", id, () =>
                consumables.DeleteVarietyAsync(new VarietyId(Required(id, "品種")), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.ArrivalAdd).MapPost("/varieties/{id}/expected-arrivals", (string id, ExpectedArrivalBody body, CancellationToken cancellationToken) =>
            RunHostRoleAsync(consumableHostRoleOnScreen, logger, "入庫の予定の追加", body.Consumable ?? "", () =>
                consumables.AddExpectedArrivalAsync(new ConsumableId(Required(body.Consumable, "消耗品の ID")), new VarietyId(Required(id, "品種")), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.ArrivalRemove).MapPost("/expected-arrivals/{consumableId}/delete", (string consumableId, CancellationToken cancellationToken) =>
            RunHostRoleAsync(consumableHostRoleOnScreen, logger, "入庫の予定の削除", consumableId, () =>
                consumables.RemoveExpectedArrivalAsync(new ConsumableId(Required(consumableId, "消耗品の ID")), cancellationToken)));
    }

    /// <summary>消耗品の上位の役割の構成の操作。消耗品のスタンダードなら、頼みの中身を見ずに断る（<c>hostRole</c>。何も変えていない）。</summary>
    private static Task<IResult> RunHostRoleAsync(bool hostRoleOnScreen, ILogger logger, string operation, string target, Func<Task<ConfigurationChangeResult>> action)
    {
        if (hostRoleOnScreen)
        {
            return RunAsync(logger, operation, target, action);
        }

        LogDone(logger, operation, target, WorkEndpoints.HostRole);
        return Task.FromResult(Results.Json(new OperationResponse(WorkEndpoints.HostRole)));
    }

    private static void MapEquipmentEndpoints(IEndpointRouteBuilder commands, ConsumablesService consumables, Func<IReadOnlySet<PanelId>> transferPanels, ILogger logger, bool consumableHostRoleOnScreen)
    {
        commands.MapGroup("").RequireScreenCommand(PermissionName.EquipmentAdd).MapPost("/devices", (DeviceBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "装置の追加", body.SerialNumber ?? "", () => string.IsNullOrWhiteSpace(body.Kind)
                ? consumables.AddDeviceAsync(ToDevice(body.SerialNumber, body), transferPanels(), cancellationToken)
                : consumables.AddDeviceAsync(ToDevice(body.SerialNumber, body), new DeviceKind(body.Kind), transferPanels(), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.EquipmentEdit).MapPost("/devices/{id}/edit", (string id, DeviceBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "装置の変更", id, () => string.IsNullOrWhiteSpace(body.Kind)
                ? consumables.UpdateDeviceAsync(ToDevice(id, body), transferPanels(), cancellationToken)
                : consumables.UpdateDeviceAsync(ToDevice(id, body), new DeviceKind(body.Kind), transferPanels(), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.EquipmentDelete).MapPost("/devices/{id}/delete", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "装置の削除", id, () =>
                consumables.DeleteDeviceAsync(new DeviceSerialNumber(Required(id, "装置")), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.StationAdd).MapPost("/stations", (StationBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ステーションの追加", body.SerialNumber ?? "", () =>
                consumables.AddStationAsync(ToStation(body.SerialNumber, body), transferPanels(), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.StationEdit).MapPost("/stations/{id}/edit", (string id, StationBody body, CancellationToken cancellationToken) =>
            RunAsync(logger, "ステーションの変更", id, () =>
                consumables.UpdateStationAsync(ToStation(id, body), transferPanels(), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.StationSelection).MapPost("/station-selection", (StationSelectionBody body, CancellationToken cancellationToken) =>
            RunHostRoleAsync(consumableHostRoleOnScreen, logger, "ステーションの選び方の設定", body.Rule ?? "", () =>
                consumables.SetStationSelectionAsync(ToSelection(body.Rule), cancellationToken)));

        commands.MapGroup("").RequireScreenCommand(PermissionName.StationDelete).MapPost("/stations/{id}/delete", (string id, CancellationToken cancellationToken) =>
            RunAsync(logger, "ステーションの削除", id, () =>
                consumables.DeleteStationAsync(new StationSerialNumber(Required(id, "ステーション")), cancellationToken)));
    }

    private static DeviceLayout ToDevice(string? id, DeviceBody body) =>
        new(
            new DeviceSerialNumber(Required(id, "装置")),
            new PanelId(Required(body.Panel, "受け渡しパネル")),
            body.Slots ?? throw new ArgumentException("ストッカーごとのスロットの数を指定してください。", nameof(body)),
            body.PlatePlaces ?? 0)
        {
            SlotRanks = (body.SlotRanks ?? []).ToDictionary(r => new SlotRef(r.Stocker, r.Slot), r => r.Rank),
        };

    /// <summary>画面から届いたステーションの構成にする。扱える消耗品の種類がないか、知らない ID なら頼みの誤り（400）。</summary>
    private static StationLayout ToStation(string? id, StationBody body) =>
        new(
            new StationSerialNumber(Required(id, "ステーション")),
            new PanelId(Required(body.Panel, "受け渡しパネル")),
            [.. (body.Kinds ?? throw new ArgumentException("扱える消耗品の種類を指定してください。", nameof(body))).Select(kind => ConsumableKind.FromId(Required(kind, "消耗品の種類")))]);

    /// <summary>消耗品の種類の設定を作る。運び方に合わない項目が来たら、頼みの誤り（400）。</summary>
    private static ConsumableKindSettings ToKind(string? id, KindBody body)
    {
        var kind = ConsumableKind.FromId(Required(id, "消耗品の種類"));
        KindCarriage carriage = (body.Plate, body.Carrier, body.Capacity) switch
        {
            ({ } plate, null, null) => new PlateCarriage(new PlateTypeId(plate)),
            (null, { } carrier, { } capacity) => new CarrierCarriage(new CarrierTypeId(carrier), capacity),
            _ => throw new ArgumentException("プレートの種類か、キャリアの種類と個数のどちらかを指定してください。", nameof(body)),
        };
        return new ConsumableKindSettings(kind, new ProcessTypeId(Required(body.ProcessType, "加工の種類")), carriage);
    }

    private static PlateTypeSettings ToPlateType(string? id, PlateTypeBody body) =>
        new(
            new PlateTypeId(Required(id, "プレートの種類")),
            body.Capacity ?? throw new ArgumentException("1枚に載る個数を指定してください。", nameof(body)));

    /// <summary>画面から届いた順位を、品種の優先度にする（null なら設定しない）。1 未満は頼みの誤り（400）。</summary>

    /// <summary>画面から届いた選び方にする。知らない選び方は頼みの誤り（400）。</summary>
    private static StationSelectionRule ToSelection(string? rule) => rule switch
    {
        "nearest" => StationSelectionRule.Nearest,
        "oldest" => StationSelectionRule.Oldest,
        _ => throw new ArgumentException($"知らないステーションの選び方です（{rule}）。", nameof(rule)),
    };

    private static string Required(string? value, string name) =>
        string.IsNullOrWhiteSpace(value) ? throw new ArgumentException($"{name}を指定してください。", nameof(value)) : value;

    private static string ResultText(ConfigurationChangeResult result) => result switch
    {
        ConfigurationChangeResult.Saved => "saved",
        ConfigurationChangeResult.AlreadyRegistered => "alreadyRegistered",
        ConfigurationChangeResult.NotFound => "notFound",
        ConfigurationChangeResult.InUse => "inUse",
        ConfigurationChangeResult.PanelUnavailable => "panelUnavailable",
        ConfigurationChangeResult.SlotsOccupied => "slotsOccupied",
        ConfigurationChangeResult.PlacesOccupied => "placesOccupied",
        ConfigurationChangeResult.ExceedsStockerSetting => "exceedsStockerSetting",
        ConfigurationChangeResult.KindRequired => "kindRequired",
        ConfigurationChangeResult.KindConflict => "kindConflict",
        ConfigurationChangeResult.TransferInProgress => "transferInProgress",
        _ => throw new InvalidOperationException($"知らない消耗品の構成の変更の結果です（{result}）。"),
    };

    private static async Task<IResult> RunAsync(ILogger logger, string operation, string target, Func<Task<ConfigurationChangeResult>> action)
    {
        try
        {
            var result = ResultText(await action().ConfigureAwait(false));
            LogDone(logger, operation, target, result);
            return Results.Json(new OperationResponse(result));
        }
        catch (ArgumentException exception)
        {
            // 頼みの形が正しくない（名前が空、個数が1未満など）。値を作れないので、消耗品の管理には届いておらず、何も変えていない
            LogRefused(logger, operation, target, exception.Message);
            return Results.BadRequest(new OperationResponse("invalid"));
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）の結果：{Result}")]
    private static partial void LogDone(ILogger logger, string operation, string target, string result);

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Target}）を受け付けませんでした：{Reason}")]
    private static partial void LogRefused(ILogger logger, string operation, string target, string reason);

    private sealed record OperationResponse(string Result) : IOperationOutcome;

    private sealed record ProcessTypeBody(string? Id);

    private sealed record KindBody(string? ProcessType, string? Plate, string? Carrier, int? Capacity);

    private sealed record PlateCarrierBody(string? Carrier);

    private sealed record PlateTypeBody(string? Id, int? Capacity);

    private sealed record VarietyBody(string? Id, string? Kind);

    private sealed record ExpectedArrivalBody(string? Consumable);

    /// <param name="SlotRanks">入れるスロットの優先順位（順位を設定したスロットだけ）。省けば設定しない。</param>
    /// <param name="PlatePlaces">プレートの置き場所の枚数。省けば 0。</param>
    private sealed record DeviceBody(string? SerialNumber, string? Panel, IReadOnlyList<int>? Slots, IReadOnlyList<SlotRankBody>? SlotRanks, int? PlatePlaces = null, string? Kind = null);

    private sealed record SlotRankBody(int Stocker, int Slot, int Rank);

    /// <param name="Kinds">扱える消耗品の種類の ID（1つ以上）。</param>
    /// <param name="Rule">選び方（<c>nearest</c>：装置から近い順、<c>oldest</c>：古いものから）。</param>
    private sealed record StationSelectionBody(string? Rule);

    private sealed record StationBody(string? SerialNumber, string? Panel, IReadOnlyList<string>? Kinds);
}
