using FlowHub.Dispatching.Application;
using FlowHub.Identity.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 画面から AGV を操作する HTTP の窓口（<c>/agvs/{agvSerialNumber}/…</c>）。AGV との通信の窓口（<c>/agv/…</c>）とは別。
/// </summary>
/// <remarks>
/// 返す形は <c>{ "result": "…" }</c>。
/// - 受け付けた：200 と <c>accepted</c>（マニュアルの行き先は <c>alreadyThere</c>、<c>noRoute</c>、<c>blocked</c>、<c>arrivalHeadingNotAllowed</c> もある）。
/// - 位置のパネルをほかの AGV が予約していた：200 と <c>reserved</c>。
/// - 今の状態では受け付けられない（マニュアルでない、走っている途中など）：200 と <c>notAllowed</c>。状態は何も変えていない。
/// - 知らない AGV：200 と <c>notFound</c>（業務の断りは 200 と result。上位の窓口と同じ形。2026-12-21）。
/// - 頼みの形が正しくない（知らないステータス、マップにないパネルなど）：400。
/// すべての操作で通常ログイン・各操作の権限・CSRF トークンを確認する。
/// </remarks>
internal static partial class AgvOperationEndpoints
{
    public static RouteGroupBuilder MapAgvOperationEndpoints(this IEndpointRouteBuilder endpoints, TrafficService traffic, DispatchingService dispatching, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(traffic);
        ArgumentNullException.ThrowIfNull(dispatching);
        ArgumentNullException.ThrowIfNull(logger);

        var group = endpoints.MapGroup("/agvs/{agvSerialNumber}").RequirePage(PermissionName.ViewMap);
        Task<IResult> Run(string agvSerialNumber, string operation, Func<AgvSerialNumber, Task<string>> action) => RunAsync(traffic, logger, agvSerialNumber, operation, action);

        var emergencyStop = group.MapGroup("/emergency-stop").RequireScreenCommand(PermissionName.EmergencyStop);
        emergencyStop.MapPost("", (string agvSerialNumber, CancellationToken cancellationToken) =>
            Run(agvSerialNumber, "緊急停止", async id =>
            {
                await traffic.EmergencyStopAsync(id, cancellationToken).ConfigureAwait(false);
                return Accepted;
            }));

        group.MapGroup("").RequireScreenCommand(PermissionName.AlarmClear).MapPost("/alarm-clear", (string agvSerialNumber, CancellationToken cancellationToken) =>
            Run(agvSerialNumber, "アラームクリア", async id =>
            {
                await traffic.ClearAlarmAsync(id, cancellationToken).ConfigureAwait(false);
                return Accepted;
            }));

        group.MapGroup("").RequireScreenCommand(PermissionName.PositionReset).MapPost("/position-reset", (string agvSerialNumber, PositionBody body, CancellationToken cancellationToken) =>
            Run(agvSerialNumber, "位置リセット", async id =>
            {
                var position = body.ToPosition() ?? throw new ArgumentException("位置（パネルと向き）を指定してください。", nameof(body));
                return await traffic.ResetPositionAsync(id, position, cancellationToken).ConfigureAwait(false) ? Accepted : Reserved;
            }));

        var control = group.MapGroup("/control").RequireScreenCommand(PermissionName.ControlBasic, PermissionName.ControlAdvanced);
        control.MapPost("", (string agvSerialNumber, ControlBody body, HttpContext http, CancellationToken cancellationToken) =>
            Run(agvSerialNumber, "コントロールステータスの切り替え", async id =>
            {
                var target = ParseControl(body.Status);
                var position = new PositionBody(body.Panel, body.Heading).ToPosition() is { } known
                    ? PositionReset.To(known.Panel, known.Heading)
                    : PositionReset.None;
                var permissions = http.Features.Get<CurrentAccount>()!.Permissions;
                void CheckPermission(ControlStatus current)
                {
                    var basic = IsBasicControl(current) && IsBasicControl(target);
                    if (!permissions.Contains(basic ? PermissionName.ControlBasic : PermissionName.ControlAdvanced))
                        throw new ControlChangePermissionException();
                }
                return await dispatching.ChangeControlStatusAsync(id, target, position, CheckPermission, cancellationToken).ConfigureAwait(false) ? Accepted : Reserved;
            }));

        var manual = group.MapGroup("/manual");
        manual.MapGroup("").RequireScreenCommand(PermissionName.ManualMove).MapPost("/move", (string agvSerialNumber, ManualMoveBody body, CancellationToken cancellationToken) =>
            Run(agvSerialNumber, "マニュアルの行き先", async id =>
            {
                var destination = string.IsNullOrWhiteSpace(body.Destination) ? throw new ArgumentException("行き先を指定してください。", nameof(body)) : new PanelId(body.Destination);
                var arrival = body.Arrival is { } degrees ? new Heading(degrees) : (Heading?)null;
                var result = await traffic.ManualMoveAsync(id, destination, arrival, cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    ManualMoveResult.Started => Accepted,
                    ManualMoveResult.AlreadyThere => "alreadyThere",
                    ManualMoveResult.NoRoute => "noRoute",
                    ManualMoveResult.Blocked => "blocked",
                    ManualMoveResult.ArrivalHeadingNotAllowed => "arrivalHeadingNotAllowed",
                    _ => throw new InvalidOperationException($"知らないマニュアルの行き先の結果です（{result}）。"),
                };
            }));

        manual.MapGroup("").RequireScreenCommand(PermissionName.ManualStep).MapPost("/step", (string agvSerialNumber, ManualStepBody body, CancellationToken cancellationToken) =>
            Run(agvSerialNumber, "マニュアルの1つずつの動作", async id =>
            {
                var result = await traffic.ManualStepAsync(id, body.ToStep(), cancellationToken).ConfigureAwait(false);
                return result switch
                {
                    ManualStepResult.Accepted => Accepted,
                    ManualStepResult.Blocked => "blocked",
                    ManualStepResult.NotAllowed => NotAllowed,
                    _ => throw new InvalidOperationException($"知らないマニュアルの動作の結果です（{result}）。"),
                };
            }));

        manual.MapGroup("").RequireScreenCommand(PermissionName.ManualCarrier).MapPost("/carrier", (string agvSerialNumber, ManualCarrierBody body, CancellationToken cancellationToken) =>
            Run(agvSerialNumber, "マニュアルのキャリアの上げ下げ", async id =>
            {
                switch (body.Action)
                {
                    case "raise":
                        await traffic.ManualRaiseCarrierAsync(id, cancellationToken).ConfigureAwait(false);
                        break;
                    case "lower":
                        await traffic.ManualLowerCarrierAsync(id, cancellationToken).ConfigureAwait(false);
                        break;
                    default:
                        throw new ArgumentException($"知らないキャリアの操作です（{body.Action}）。", nameof(body));
                }

                return Accepted;
            }));

        return group;
    }

    private const string Accepted = "accepted";
    private const string Reserved = "reserved";
    private const string NotAllowed = "notAllowed";
    private const string NotFound = "notFound";

    private static async Task<IResult> RunAsync(TrafficService traffic, ILogger logger, string agvSerialNumber, string operation, Func<AgvSerialNumber, Task<string>> action)
    {
        if (string.IsNullOrWhiteSpace(agvSerialNumber) || traffic.ListAgvs().All(a => a.Id.Value != agvSerialNumber))
        {
            return Results.Json(new OperationResponse(NotFound));
        }

        var id = new AgvSerialNumber(agvSerialNumber);
        try
        {
            return Results.Json(new OperationResponse(await action(id).ConfigureAwait(false)));
        }
        catch (ArgumentException exception)
        {
            // 頼みの形が正しくない。交通整理と配車は、確かめてから状態を変えるので、何も変えていない
            LogRefused(logger, operation, agvSerialNumber, exception.Message);
            return Results.BadRequest(new OperationResponse("invalid"));
        }
        catch (ControlChangePermissionException exception)
        {
            LogRefused(logger, operation, agvSerialNumber, exception.Message);
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
        catch (InvalidOperationException exception)
        {
            // 今の状態では受け付けられない。交通整理と配車は、確かめてから状態を変えるので、何も変えていない
            LogRefused(logger, operation, agvSerialNumber, exception.Message);
            return Results.Json(new OperationResponse(NotAllowed));
        }
    }

    private sealed class ControlChangePermissionException() : Exception("コントロールステータスを切り替える権限がありません。");

    private static bool IsBasicControl(ControlStatus status) => status switch
    {
        ControlStatus.Auto or ControlStatus.AssignmentPaused => true,
        ControlStatus.Manual or ControlStatus.Locked or ControlStatus.Detached => false,
        _ => throw new ArgumentOutOfRangeException(nameof(status)),
    };

    private static ControlStatus ParseControl(string? status) => status switch
    {
        "auto" => ControlStatus.Auto,
        "assignmentPaused" => ControlStatus.AssignmentPaused,
        "manual" => ControlStatus.Manual,
        "locked" => ControlStatus.Locked,
        "detached" => ControlStatus.Detached,
        _ => throw new ArgumentException($"知らないコントロールステータスです（{status}）。", nameof(status)),
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "画面からの {Operation}（{Agv}）を受け付けませんでした：{Reason}")]
    private static partial void LogRefused(ILogger logger, string operation, string agv, string reason);

    /// <summary>操作の結果。</summary>
    private sealed record OperationResponse(string Result);

    /// <summary>位置（パネルと向き）。どちらもないときは「位置なし」、片方だけのときは形の誤り。</summary>
    private sealed record PositionBody(string? Panel, int? Heading)
    {
        public KnownAgvPosition? ToPosition() => (Panel, Heading) switch
        {
            (null, null) => null,
            ({ } panel, { } heading) when !string.IsNullOrWhiteSpace(panel) => new KnownAgvPosition(new PanelId(panel), new Heading(heading)),
            _ => throw new ArgumentException("位置は、パネルと向きの両方を指定してください。"),
        };
    }

    private sealed record ControlBody(string? Status, string? Panel, int? Heading);

    private sealed record ManualMoveBody(string? Destination, int? Arrival);

    private sealed record ManualStepBody(string? Kind, int? Heading)
    {
        public ManualStep ToStep() => (Kind, Heading) switch
        {
            ("forward", null) => new ManualForward(),
            ("backward", null) => new ManualBackward(),
            ("rotate", { } heading) => new ManualRotate(heading),
            ("freeRotate", { } heading) => new ManualFreeRotate(heading),
            _ => throw new ArgumentException($"知らない動作か、向きの指定が合いません（{Kind}）。"),
        };
    }

    private sealed record ManualCarrierBody(string? Action);
}
