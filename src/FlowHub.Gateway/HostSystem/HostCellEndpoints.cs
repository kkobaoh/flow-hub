using System.Text.Json.Nodes;
using FlowHub.HostLink.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FlowHub.Gateway.HostSystem;

/// <summary>
/// セルとしての窓口の HTTP の口（docs/host-protocol.md「セルとしての窓口」）。上位が、入庫の指定・指定の取り消し・優先度の変更・運転のスタートと停止を POST で送り、
/// 問い合わせを GET で取りに来る。通信の形（JSON）は、ここで、上位との連携の公開の形（<see cref="IHostCellLink"/>）に写す。
/// </summary>
internal static class HostCellEndpoints
{
    /// <summary>セルとしての窓口の口を、<c>/host/cell</c> の下に登録する（キーの確かめと、上位とつないでいるかの確かめは、手前のフィルターがする）。</summary>
    public static void MapCellEndpoints(this RouteGroupBuilder group, HostWindow<IHostCellLink> cell, IGatewayAlerts alerts)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(alerts);

        group.MapPost("/designations", (HttpRequest request, CancellationToken cancellationToken) =>
            HostEndpoints.ReceiveAsync(
                request, alerts, HostCellMessages.ParseDesignation, async (designation, token) => HostCellMessages.Answer(await cell.Link.DesignateAsync(designation, token).ConfigureAwait(false)), cancellationToken));
        group.MapPost("/designations/cancellations", (HttpRequest request, CancellationToken cancellationToken) =>
            HostEndpoints.ReceiveAsync(
                request, alerts, HostCellMessages.ParseCancellation, async (work, token) => HostCellMessages.CancelResult(await cell.Link.CancelDesignationAsync(work, token).ConfigureAwait(false)), cancellationToken));
        group.MapPost("/works/priority", (HttpRequest request, CancellationToken cancellationToken) =>
            HostEndpoints.ReceiveAsync(
                request,
                alerts,
                HostCellMessages.ParsePriorityChange,
                async (change, token) => HostCellMessages.PriorityResult(await cell.Link.ChangePriorityAsync(change.Work, change.Priority, token).ConfigureAwait(false)),
                cancellationToken));

        // 運転のスタートと停止は、中身のない頼み（中身は読まない）
        group.MapPost("/operation/start", async (CancellationToken cancellationToken) =>
            Json(HostCellMessages.StartResult(await cell.Link.StartOperationAsync(cancellationToken).ConfigureAwait(false))));
        group.MapPost("/operation/stop", async (CancellationToken cancellationToken) =>
        {
            await cell.Link.StopOperationAsync(cancellationToken).ConfigureAwait(false);
            return Json(HostCellMessages.Stopped());
        });

        group.MapGet("/works", () => Json(HostCellMessages.Works(cell.Link.Works(), cell.Link.PendingDesignations())));
        group.MapGet("/devices", () => Json(HostCellMessages.Devices(cell.Link.Devices())));
        group.MapGet("/agvs", () => Json(HostMessages.Agvs(cell.Link.Agvs())));
        group.MapGet("/status", () => Json(HostCellMessages.Status(cell.Link.Status())));
    }

    private static IResult Json(JsonObject json) => HostEndpoints.Json(json, StatusCodes.Status200OK);
}
