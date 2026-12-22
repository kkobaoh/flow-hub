using System.Text.Json.Nodes;
using FlowHub.HostLink.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FlowHub.Gateway.HostSystem;

/// <summary>
/// 上位システムとの通信の HTTP の窓口（docs/host-protocol.md）。上位が、搬送の頼み・取りやめ・「物が外へ出た」の知らせを POST で送り、問い合わせを GET で取りに来る。
/// </summary>
/// <remarks>
/// 通信の形（JSON）は、この窓口で、上位との連携の公開の形（<see cref="IHostWorkLink"/>）に写す。上位との連携は、JSON を知らない。
/// 窓口は、設定したキー（<see cref="HostAccessKey"/>）で守る。合わなければ、何も渡さずに 401 で断って知らせる。
/// </remarks>
public static class HostEndpoints
{
    /// <summary>上位がキーを付ける、HTTP のヘッダーの名前。</summary>
    public const string KeyHeader = "X-FlowHub-Key";

    private const string JsonContentType = "application/json";

    /// <summary>
    /// 上位との通信の窓口を登録する。窓口は、役割ごとに：ワークの搬送の頼みの窓口（<c>/host/works/…</c>。スタンダード・コネクテッド）、
    /// セルとしての窓口（<c>/host/cell/…</c>。上位とつなぐインテグレーテッド）、消耗品の入れ物の搬送の頼みの窓口（<c>/host/consumables/…</c>。消耗品のスタンダード）。
    /// 選んでいない窓口は、「連携していない」と断る（409）。AGV の一覧と全体の状態（<c>/host/agvs</c>、<c>/host/status</c>）は、ワークか消耗品の搬送の頼みの窓口が
    /// あれば答える（ワークの窓口を先に使う。どちらの窓口も、同じ様子を答える）。
    /// </summary>
    /// <param name="works">ワークの搬送の頼みの窓口。</param>
    /// <param name="cell">セルとしての窓口。</param>
    /// <param name="consumables">消耗品の入れ物の搬送の頼みの窓口。</param>
    public static RouteGroupBuilder MapHostEndpoints(
        this IEndpointRouteBuilder endpoints, HostWindow<IHostWorkLink> works, HostWindow<IHostCellLink> cell, HostWindow<IHostConsumableLink> consumables, HostAccessKey key, IGatewayAlerts alerts)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(works);
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(consumables);
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(alerts);

        var host = endpoints.MapGroup("/host");
        host.AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request;
            var presented = request.Headers.TryGetValue(KeyHeader, out var values) ? values.ToString() : null;
            if (!key.Matches(presented))
            {
                await alerts.HostKeyRejectedAsync(Name(request), context.HttpContext.RequestAborted).ConfigureAwait(false);
                return Results.Unauthorized();
            }

            if (key.IsPrevious(presented))
            {
                await alerts.HostPreviousKeyUsedAsync(Name(request), context.HttpContext.RequestAborted).ConfigureAwait(false);
            }

            return await next(context).ConfigureAwait(false);
        });

        // セルとしての窓口：上位とつなぐインテグレーテッドでなければ、中身を読まずに断る
        var cells = host.MapGroup("/cell");
        RequireLinked(cells, cell.IsLinked);
        cells.MapCellEndpoints(cell, alerts);

        // 消耗品の入れ物の搬送の頼みの窓口：消耗品の搬送が上位と連携していなければ、中身を読まずに断る
        var containers = host.MapGroup("/consumables");
        RequireLinked(containers, consumables.IsLinked);
        containers.MapConsumableEndpoints(consumables, alerts);

        // AGV の一覧と全体の状態：ワークか消耗品の搬送の頼みの窓口があれば答える
        var shared = host.MapGroup("");
        RequireLinked(shared, works.IsLinked || consumables.IsLinked);
        shared.MapGet("/agvs", () => Json(HostMessages.Agvs(works.IsLinked ? works.Link.Agvs() : consumables.Link.Agvs()), StatusCodes.Status200OK));
        shared.MapGet("/status", () => Json(HostMessages.SystemStatus(works.IsLinked ? works.Link.SystemStatus() : consumables.Link.SystemStatus()), StatusCodes.Status200OK));

        // ワークの搬送の頼みの窓口：ワークの搬送が上位と連携していなければ、中身を読まずに断る
        var group = host.MapGroup("");
        RequireLinked(group, works.IsLinked);

        group.MapPost("/works/transports", (HttpRequest request, CancellationToken cancellationToken) =>
            ReceiveAsync(request, alerts, HostMessages.ParseTransportRequest, async (transport, token) => HostMessages.Answer(await works.Link.RequestTransportAsync(transport, token).ConfigureAwait(false)), cancellationToken));
        group.MapPost("/works/cancellations", (HttpRequest request, CancellationToken cancellationToken) =>
            ReceiveAsync(request, alerts, HostMessages.ParseCancellation, async (command, token) => HostMessages.CancelResult(await works.Link.CancelAsync(command, token).ConfigureAwait(false)), cancellationToken));
        group.MapPost("/works/removals", (HttpRequest request, CancellationToken cancellationToken) =>
            ReceiveAsync(request, alerts, HostMessages.ParseRemoval, async (work, token) => HostMessages.RemovalResult(await works.Link.ReportTakenOutAsync(work, token).ConfigureAwait(false)), cancellationToken));
        group.MapGet("/works/transports", () => Json(HostMessages.Transports(works.Link.Transports()), StatusCodes.Status200OK));
        group.MapGet("/works/locations", () => Json(HostMessages.WorkLocations(works.Link.WorkLocations()), StatusCodes.Status200OK));
        return host;
    }

    /// <summary>上位とつないでいなければ、中身を読まずに「連携していない」と断る（409）。</summary>
    private static void RequireLinked(RouteGroupBuilder group, bool linked) =>
        group.AddEndpointFilter(async (context, next) =>
            linked ? await next(context).ConfigureAwait(false) : Json(HostMessages.Refused(HostRequestRefusal.NotLinked), StatusCodes.Status409Conflict));

    /// <summary>
    /// 頼みか知らせが届いた。形式が読めなければ、渡さずに「読めない頼み」で断って知らせる（400）。読めたら、上位との連携の窓口へ渡して、答えを返す。
    /// </summary>
    internal static async Task<IResult> ReceiveAsync<T>(
        HttpRequest request, IGatewayAlerts alerts, Func<string, T?> parse, Func<T, CancellationToken, Task<JsonObject>> handle, CancellationToken cancellationToken)
        where T : class
    {
        using var reader = new StreamReader(request.Body);
        var body = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        if (parse(body) is not { } parsed)
        {
            await alerts.UnreadableHostRequestAsync(Name(request), body, cancellationToken).ConfigureAwait(false);
            return Json(HostMessages.Refused(HostRequestRefusal.Unreadable), StatusCodes.Status400BadRequest);
        }

        return Json(await handle(parsed, cancellationToken).ConfigureAwait(false), StatusCodes.Status200OK);
    }

    /// <summary>どの頼みか（知らせに使う。メソッドと道。キーや中身は入れない）。</summary>
    private static string Name(HttpRequest request) => $"{request.Method} {request.Path}";

    internal static IResult Json(JsonObject json, int statusCode) => Results.Content(json.ToJsonString(), JsonContentType, statusCode: statusCode);
}
