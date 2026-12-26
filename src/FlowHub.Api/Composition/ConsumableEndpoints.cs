using FlowHub.Identity.Contracts;
using FlowHub.Api.Composition.Screens;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.ToolPlanning.Application;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// 画面から消耗品を操作する HTTP の窓口（装置とストッカー、ステーションの在庫の画面）。
/// </summary>
/// <remarks>
/// 返す形は <c>{ "result": "…" }</c>。
/// - ストッカーの設定（<c>POST /devices/{deviceId}/stocker-setting</c>）：<c>saved</c>、<c>exceedsSlots</c>（個数の合計がスロットの数を超えている。保存していない）。
/// - 置き場所の「確かめてください」を解く（<c>POST /devices/{deviceId}/plate-places/{place}/resolve-check</c>）：<c>resolved</c>、<c>notNeedingCheck</c>（もう「確かめてください」ではない）。装置にない置き場所は 400、知らない装置は 200 と <c>notFound</c>（2026-12-21）。
/// - 出庫（<c>POST /consumables/{id}/ship</c>）：<c>requested</c>、<c>notAtStation</c>（ステーションにない）、<c>inAssignedTransport</c>（AGV を割り当て済みの、届ける搬送に入っている）、<c>alreadyRequested</c>（もう出庫を頼んで、まだ出ていない。ステーションへは2回頼まない）。
/// - 要確認を直す（<c>POST /consumables/{id}/correct</c>）：<c>corrected</c>、<c>notNeedingCheck</c>（もうステーションにある要確認の消耗品ではない）。
/// - 指名（<c>POST /consumables/{id}/designate</c>、<c>{ "device": "…" }</c>）：<c>designated</c>、<c>notDesignatable</c>（ステーションにある、要確認でない新品で、予約も出庫の頼みも指名もないものではない）。
/// - 指名の取り消し（<c>POST /consumables/{id}/cancel-designation</c>）：<c>canceled</c>、<c>inAssignedTransport</c>（AGV を割り当て済みの、届ける搬送に入っている）。
/// - 在庫の手入力（<c>POST /consumables</c>（登録）、<c>/consumables/{id}/edit</c>、<c>/consumables/{id}/delete</c>）：<c>saved</c>、<c>alreadyRegistered</c>、<c>notFound</c>、<c>notEditable</c>（AGV の中、加工部・受け渡し部にある、出庫を頼んだもの）、<c>inAssignedTransport</c>、<c>slotTaken</c>、<c>noPlateAtPlace</c>・<c>placeNeedsCheck</c>・<c>plateTypeMismatch</c>・<c>plateMixedKinds</c>・<c>plateFull</c>・<c>plateInTransport</c>（プレートの置き場所に入れられない）。所在は <c>{ "kind": "station", "stationSerialNumber": "…" }</c>、<c>{ "kind": "slot", "deviceSerialNumber": "…", "stocker": 1, "slot": 1 }</c>、<c>{ "kind": "plate", "deviceSerialNumber": "…", "place": 1 }</c> のどれか。
/// - 出庫の頼みを取り消す（<c>POST /consumables/{id}/cancel-shipment</c>）：<c>canceled</c>、<c>notRequested</c>（出庫を頼んでいない。知らない消耗品も）。ステーションへは知らせない。
/// - 補充の待ちを 0 に戻す（<c>POST /consumables/replenishments/{variety}/reset</c>）：<c>reset</c>、<c>notWaiting</c>（その品種の補充を待っていない）。知らない品種は 400。
/// - これまでの動き（<c>GET /consumables/{id}/history?skip=0</c>）：新しい順に 50 件と、まだ古い記録があるか（<c>{ "entries": [...], "hasMore": true }</c>）。削除した消耗品の記録も読める。
/// - 「廃棄した」記録（<c>GET /consumables/{id}/discarded</c>）：<c>found</c>（品種、新品・中古品、排出したステーション、日時を添える）、<c>notFound</c>。
/// - 断ったときは、何も変えていない。頼みの形が正しくない（知らない品種、負の個数、知らない届け先の装置など）：400。ストッカーの設定の知らない装置：200 と <c>notFound</c>（2026-12-21）。
/// ストッカー設定と消耗品操作では、ログイン・操作権限・CSRF トークンを確認する。
/// </remarks>
internal static class ConsumableEndpoints
{
    public static void MapConsumableEndpoints(this IEndpointRouteBuilder endpoints, ConsumablesService consumables, ToolPlanningService toolPlanning, ILogger logger, SettingsRevisions revisions)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(consumables);
        ArgumentNullException.ThrowIfNull(toolPlanning);
        ArgumentNullException.ThrowIfNull(logger);

        var stockerSettings = endpoints.MapGroup("/devices/{deviceId}").RequirePage(PermissionName.ViewDevices).RequireRevision(revisions).RequireScreenCommand(PermissionName.StockerSetting);
        stockerSettings.MapPost("/stocker-setting", (string deviceId, StockerSettingBody body, CancellationToken cancellationToken) =>
        {
            if (consumables.Devices.All(d => d.Value != deviceId))
            {
                return Task.FromResult(Results.Json(new { result = "notFound" })); // 知らない装置（200 と result。2026-12-21）
            }

            return RunAsync(logger, "ストッカーの設定", deviceId, async () =>
            {
                var rows = body.Counts ?? throw new ArgumentException("品種ごとの個数を指定してください。", nameof(body));
                var counts = rows.ToDictionary(c => ToVariety(c.Variety), c => c.Count ?? throw new ArgumentException("個数を指定してください。", nameof(body)));
                var priorities = rows
                    .Where(c => c.Priority is not null)
                    .ToDictionary(c => ToVariety(c.Variety), c => DevicePriority.Rank(c.Priority!.Value));
                // 置き場所を送ってこなければ（スロットだけの画面）、置き場所の設定はそのままにする
                var result = body.Places is { } places
                    ? await consumables.SetStockerSettingAsync(new DeviceSerialNumber(deviceId), counts, priorities, ToPlaces(places), cancellationToken).ConfigureAwait(false)
                    : await consumables.SetStockerSettingAsync(new DeviceSerialNumber(deviceId), counts, priorities, cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    StockerSettingResult.Saved => "saved",
                    StockerSettingResult.ExceedsSlots => "exceedsSlots",
                    StockerSettingResult.NoSuchPlace => "noSuchPlace",
                    StockerSettingResult.WrongCarriage => "wrongCarriage",
                    StockerSettingResult.MixedKinds => "mixedKinds",
                    StockerSettingResult.ExceedsPlateCapacity => "exceedsPlateCapacity",
                    _ => throw new InvalidOperationException($"知らないストッカーの設定の結果です（{result}）。"),
                };
            });
        });

        // プレートの置き場所の「確かめてください」を解く（装置とストッカーの画面。パーミッションは在庫の手入力（修正）と同じ）
        endpoints.MapGroup("/devices/{deviceId}/plate-places/{place:int}").RequirePage(PermissionName.ViewDevices).RequireScreenCommand(PermissionName.ConsumableCorrect).MapPost("/resolve-check", (string deviceId, int place, CancellationToken cancellationToken) =>
        {
            if (consumables.Devices.All(d => d.Value != deviceId))
            {
                return Task.FromResult(Results.Json(new { result = "notFound" })); // 知らない装置（200 と result。2026-12-21）
            }

            return RunAsync(logger, "置き場所の確かめてくださいを解く", $"{deviceId} の置き場所{place}", async () =>
            {
                var result = await consumables.ResolvePlaceCheckAsync(new DeviceSerialNumber(deviceId), place, cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    PlaceCheckResult.Resolved => "resolved",
                    PlaceCheckResult.NotNeedingCheck => "notNeedingCheck",
                    _ => throw new InvalidOperationException($"知らない確かめてくださいを解いた結果です（{result}）。"),
                };
            });
        });

        var operations = endpoints.MapGroup("/consumables/{id}").RequirePage(PermissionName.ViewStation);
        operations.MapGroup("").RequireScreenCommand(PermissionName.ConsumableShip).MapPost("/ship", (string id, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            RunAsync(logger, "出庫", id, async () =>
            {
                var result = await toolPlanning.RequestShipmentAsync(ToConsumable(id), OperatorOf(user), cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    ShipmentResult.Requested => "requested",
                    ShipmentResult.NotAtStation => "notAtStation",
                    ShipmentResult.InAssignedTransport => "inAssignedTransport",
                    ShipmentResult.AlreadyRequested => "alreadyRequested",
                    _ => throw new InvalidOperationException($"知らない出庫の結果です（{result}）。"),
                };
            }));

        // 出庫の頼みを取り消す（頼みが失われたとき。パーミッションは出庫と同じ）
        operations.MapGroup("").RequireScreenCommand(PermissionName.ConsumableShip).MapPost("/cancel-shipment", (string id, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            RunAsync(logger, "出庫の頼みの取り消し", id, async () =>
            {
                var result = await consumables.CancelShipmentAsync(ToConsumable(id), OperatorOf(user), cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    ShipmentCancelResult.Canceled => "canceled",
                    ShipmentCancelResult.NotRequested => "notRequested",
                    _ => throw new InvalidOperationException($"知らない出庫の取り消しの結果です（{result}）。"),
                };
            }));

        operations.MapGroup("").RequireScreenCommand(PermissionName.ConsumableCorrect).MapPost("/correct", (string id, CorrectionBody body, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            RunAsync(logger, "要確認の修正", id, async () =>
            {
                var variety = ToVariety(body.Variety);
                var condition = ConditionText.Parse(body.Condition);
                var result = await consumables.CorrectAtStationAsync(ToConsumable(id), variety, condition, OperatorOf(user), cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    CorrectionResult.Corrected => "corrected",
                    CorrectionResult.NotNeedingCheck => "notNeedingCheck",
                    _ => throw new InvalidOperationException($"知らない要確認の修正の結果です（{result}）。"),
                };
            }));

        // 補充を頼んでまだ入っていない数を 0 に戻す（ステーションの在庫の画面。頼みが失われたとき）
        endpoints.MapGroup("/consumables/replenishments/{variety}").RequirePage(PermissionName.ViewStation).RequireScreenCommand(PermissionName.ReplenishmentWaitCancel).MapPost("/reset", (string variety, CancellationToken cancellationToken) =>
            RunAsync(logger, "補充の待ちの取り消し", variety, async () =>
            {
                var result = await consumables.ResetReplenishmentWaitAsync(ToVariety(variety), cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    ReplenishmentResetResult.Reset => "reset",
                    ReplenishmentResetResult.NotWaiting => "notWaiting",
                    _ => throw new InvalidOperationException($"知らない補充の待ちの取り消しの結果です（{result}）。"),
                };
            }));

        // これまでの動き（GET /consumables/{id}/history?skip=0）。新しいほうから決まった件数ずつ返す
        endpoints.MapGroup("/consumables/{id}").RequirePage(PermissionName.ViewConsumables).MapGet("/history", (string id, int? skip) =>
            skip is < 0
                ? Results.BadRequest()
                : Results.Ok(ConsumableHistoryView.From(consumables.ReadHistory(ToConsumable(id), skip ?? 0, ConsumableHistoryView.PageSize))));

        // 「廃棄した」記録（GET /consumables/{id}/discarded）。画面が、ID を全部入れて探して、今の記録にないときに読む
        endpoints.MapGroup("/consumables/{id}").RequirePage(PermissionName.ViewConsumables).MapGet("/discarded", (string id) =>
            consumables.TryFindDiscarded(ToConsumable(id), out var discarded)
                ? Results.Ok(DiscardedConsumableView.From(discarded))
                : Results.Json(new { result = "notFound" }));

        MapDesignationEndpoints(endpoints.MapGroup("/consumables/{id}").RequirePage(PermissionName.ViewConsumables), toolPlanning, logger);
        MapManualEntryEndpoints(endpoints.MapGroup("/consumables").RequirePage(PermissionName.ViewConsumables), toolPlanning, logger);
    }

    private static void MapManualEntryEndpoints(IEndpointRouteBuilder endpoints, ToolPlanningService toolPlanning, ILogger logger)
    {
        endpoints.MapGroup("").RequireScreenCommand(PermissionName.StockCreate).MapPost("", (RecordBody body, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            RunAsync(logger, "在庫の登録", body.Id ?? "", async () =>
            {
                var result = await toolPlanning.RegisterManuallyAsync(ToConsumable(body.Id ?? ""), ToVariety(body.Variety), ConditionText.Parse(body.Condition), ToLocation(body.Location), OperatorOf(user), cancellationToken).ConfigureAwait(false);
                return ManualText(result);
            }));

        endpoints.MapGroup("").RequireScreenCommand(PermissionName.StockUpdate).MapPost("/{id}/edit", (string id, RecordBody body, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            RunAsync(logger, "在庫の修正", id, async () =>
            {
                var result = await toolPlanning.EditManuallyAsync(ToConsumable(id), ToVariety(body.Variety), ConditionText.Parse(body.Condition), ToLocation(body.Location), OperatorOf(user), cancellationToken).ConfigureAwait(false);
                return ManualText(result);
            }));

        endpoints.MapGroup("").RequireScreenCommand(PermissionName.StockDelete).MapPost("/{id}/delete", (string id, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            RunAsync(logger, "在庫の削除", id, async () => ManualText(await toolPlanning.DeleteManuallyAsync(ToConsumable(id), OperatorOf(user), cancellationToken).ConfigureAwait(false))));
    }

    private static string ManualText(ManualEntryResult result) => result switch
    {
        ManualEntryResult.Saved => "saved",
        ManualEntryResult.AlreadyRegistered => "alreadyRegistered",
        ManualEntryResult.NotFound => "notFound",
        ManualEntryResult.NotEditable => "notEditable",
        ManualEntryResult.InAssignedTransport => "inAssignedTransport",
        ManualEntryResult.SlotTaken => "slotTaken",
        ManualEntryResult.NoPlateAtPlace => "noPlateAtPlace",
        ManualEntryResult.PlaceNeedsCheck => "placeNeedsCheck",
        ManualEntryResult.PlateTypeMismatch => "plateTypeMismatch",
        ManualEntryResult.PlateMixedKinds => "plateMixedKinds",
        ManualEntryResult.PlateFull => "plateFull",
        ManualEntryResult.PlateInTransport => "plateInTransport",
        _ => throw new InvalidOperationException($"知らない在庫の手入力の結果です（{result}）。"),
    };

    /// <summary>画面から届いた所在（ステーションか、ストッカーのスロットか、プレートの置き場所）。ほかは頼みの形の誤り。</summary>
    private static ConsumableLocation ToLocation(LocationBody? body) => body?.Kind switch
    {
        "station" when !string.IsNullOrWhiteSpace(body.StationSerialNumber) => new AtStation(new StationSerialNumber(body.StationSerialNumber)),
        "slot" when !string.IsNullOrWhiteSpace(body.DeviceSerialNumber) && body.Stocker is { } stocker && body.Slot is { } slot => new InStocker(new DeviceSerialNumber(body.DeviceSerialNumber), new SlotRef(stocker, slot)),
        "plate" when !string.IsNullOrWhiteSpace(body.DeviceSerialNumber) && body.Place is { } place => new OnPlate(new DeviceSerialNumber(body.DeviceSerialNumber), place),
        _ => throw new ArgumentException($"所在は、ステーションか、ストッカーのスロットか、プレートの置き場所を指定してください（{body?.Kind}）。", nameof(body)),
    };

    private static void MapDesignationEndpoints(IEndpointRouteBuilder endpoints, ToolPlanningService toolPlanning, ILogger logger)
    {
        endpoints.MapGroup("").RequireScreenCommand(PermissionName.Designate).MapPost("/designate", (string id, DesignationBody body, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            RunAsync(logger, "指名", id, async () =>
            {
                var device = new DeviceSerialNumber(ScreenOperation.Required(body.DeviceSerialNumber, "届け先の装置"));
                var result = await toolPlanning.DesignateAsync(device, ToConsumable(id), OperatorOf(user), cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    DesignationResult.Designated => "designated",
                    DesignationResult.NotDesignatable => "notDesignatable",
                    _ => throw new InvalidOperationException($"知らない指名の結果です（{result}）。"),
                };
            }));

        endpoints.MapGroup("").RequireScreenCommand(PermissionName.CancelDesignation).MapPost("/cancel-designation", (string id, ClaimsPrincipal user, CancellationToken cancellationToken) =>
            RunAsync(logger, "指名の取り消し", id, async () =>
            {
                var result = await toolPlanning.CancelDesignationAsync(ToConsumable(id), OperatorOf(user), cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    DesignationCancelResult.Canceled => "canceled",
                    DesignationCancelResult.InAssignedTransport => "inAssignedTransport",
                    _ => throw new InvalidOperationException($"知らない指名の取り消しの結果です（{result}）。"),
                };
            }));
    }

    /// <summary>操作した利用者（ログイン名）。ログインを確かめる窓口からだけ呼ぶ。</summary>
    private static OperatorName OperatorOf(ClaimsPrincipal user) => new(ScreenAuthorization.SignedInUserId(user));

    private static VarietyId ToVariety(string? value) => new(ScreenOperation.Required(value, "品種"));

    private static ConsumableId ToConsumable(string value) => new(ScreenOperation.Required(value, "消耗品の ID"));

    /// <summary>
    /// 操作を実行して答える。消耗品の管理が例外で断る頼み（知らない品種、負の個数など）も、頼みの形の誤りにする
    /// （消耗品の管理は、確かめてから状態を変えるので、何も変えていない）。
    /// </summary>
    private static Task<IResult> RunAsync(ILogger logger, string operation, string target, Func<Task<string>> action) =>
        ScreenOperation.RunAsync(logger, operation, target, action, static exception => exception is ArgumentException or InvalidOperationException);

    /// <summary>画面から届いた置き場所ごとの設定にする。同じ置き場所が2回あるか、1 未満の優先度は頼みの誤り（400）。</summary>
    private static Dictionary<int, PlatePlaceSetting> ToPlaces(IReadOnlyList<PlaceBody> places) =>
        places.ToDictionary(
            p => p.Place ?? throw new ArgumentException("置き場所の番号を指定してください。", nameof(places)),
            p => new PlatePlaceSetting((p.Counts ?? []).ToDictionary(c => ToVariety(c.Variety), c => c.Count ?? throw new ArgumentException("個数を指定してください。", nameof(places))))
            {
                Priority = p.Priority is { } rank ? DevicePriority.Rank(rank) : DevicePriority.Unranked,
            });

    /// <param name="Places">プレートの置き場所ごとの設定。省いたら、置き場所の設定はそのまま。</param>
    private sealed record StockerSettingBody(IReadOnlyList<CountBody>? Counts, IReadOnlyList<PlaceBody>? Places = null);

    /// <summary>置き場所1つの設定（品種と個数と、装置ごとの優先度。優先度は 1 以上で、空なら設定しない）。</summary>
    private sealed record PlaceBody(int? Place, int? Priority, IReadOnlyList<CountBody>? Counts);

    /// <summary>品種ごとの個数と、装置ごとの優先度（1 以上。空なら設定しない）。</summary>
    private sealed record CountBody(string? Variety, int? Count, int? Priority);

    private sealed record CorrectionBody(string? Variety, string? Condition);

    private sealed record DesignationBody(string? DeviceSerialNumber);

    private sealed record RecordBody(string? Id, string? Variety, string? Condition, LocationBody? Location);

    private sealed record LocationBody(string? Kind, string? StationSerialNumber, string? DeviceSerialNumber, int? Stocker, int? Slot, int? Place);
}
