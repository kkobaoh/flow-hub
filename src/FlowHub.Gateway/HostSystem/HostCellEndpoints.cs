using System.Text.Json.Nodes;
using FlowHub.HostLink.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FlowHub.Gateway.HostSystem;

/// <summary>
/// セルとしての窓口（上位とつなぐインテグレーテッド）を、上位からの HTTP の窓口へ渡す形。上位とつないでいなければ（スタンダード・コネクテッド、
/// 上位とつながないインテグレーテッド）、セルとしての窓口は「連携していない」と断る。
/// </summary>
public abstract record HostCellWindow
{
    private HostCellWindow()
    {
    }

    /// <summary>セルとしての窓口は、ない。</summary>
    public static HostCellWindow NotLinked { get; } = new NotLinkedWindow();

    /// <summary>セルとして、上位とつないでいる（指定・操作・問い合わせを、この窓口へ渡す）。</summary>
    public static HostCellWindow LinkedTo(IHostCellLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new LinkedWindow(link);
    }

    internal sealed record NotLinkedWindow : HostCellWindow;

    internal sealed record LinkedWindow(IHostCellLink Link) : HostCellWindow;
}

/// <summary>
/// セルとしての窓口の HTTP の口（docs/host-protocol.md「セルとしての窓口」）。上位が、入庫の指定・指定の取り消し・優先度の変更・運転のスタートと停止を POST で送り、
/// 問い合わせを GET で取りに来る。通信の形（JSON）は、ここで、上位との連携の公開の形（<see cref="IHostCellLink"/>）に写す。
/// </summary>
internal static class HostCellEndpoints
{
    /// <summary>セルとしての窓口の口を、<c>/host/cell</c> の下に登録する（キーの確かめと、上位とつないでいるかの確かめは、手前のフィルターがする）。</summary>
    public static void MapCellEndpoints(this RouteGroupBuilder group, HostCellWindow cell, IGatewayAlerts alerts)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(cell);
        ArgumentNullException.ThrowIfNull(alerts);

        group.MapPost("/designations", (HttpRequest request, CancellationToken cancellationToken) =>
            HostEndpoints.ReceiveAsync(
                request, alerts, HostCellMessages.ParseDesignation, async (designation, token) => HostCellMessages.Answer(await Link(cell).DesignateAsync(designation, token).ConfigureAwait(false)), cancellationToken));
        group.MapPost("/designations/cancellations", (HttpRequest request, CancellationToken cancellationToken) =>
            HostEndpoints.ReceiveAsync(
                request, alerts, HostCellMessages.ParseCancellation, async (work, token) => HostCellMessages.CancelResult(await Link(cell).CancelDesignationAsync(work, token).ConfigureAwait(false)), cancellationToken));
        group.MapPost("/works/priority", (HttpRequest request, CancellationToken cancellationToken) =>
            HostEndpoints.ReceiveAsync(
                request,
                alerts,
                HostCellMessages.ParsePriorityChange,
                async (change, token) => HostCellMessages.PriorityResult(await Link(cell).ChangePriorityAsync(change.Work, change.Priority, token).ConfigureAwait(false)),
                cancellationToken));

        // 運転のスタートと停止は、中身のない頼み（中身は読まない）
        group.MapPost("/operation/start", async (CancellationToken cancellationToken) =>
            Json(HostCellMessages.StartResult(await Link(cell).StartOperationAsync(cancellationToken).ConfigureAwait(false))));
        group.MapPost("/operation/stop", async (CancellationToken cancellationToken) =>
        {
            await Link(cell).StopOperationAsync(cancellationToken).ConfigureAwait(false);
            return Json(HostCellMessages.Stopped());
        });

        group.MapGet("/works", () => Json(HostCellMessages.Works(Link(cell).Works(), Link(cell).PendingDesignations())));
        group.MapGet("/devices", () => Json(HostCellMessages.Devices(Link(cell).Devices())));
        group.MapGet("/agvs", () => Json(HostMessages.Agvs(Link(cell).Agvs())));
        group.MapGet("/status", () => Json(HostCellMessages.Status(Link(cell).Status())));
    }

    /// <summary>セルとしての窓口（上位とつないでいなければ、手前のフィルターで断っているので、ここには来ない）。</summary>
    private static IHostCellLink Link(HostCellWindow cell) =>
        cell is HostCellWindow.LinkedWindow { Link: var link } ? link : throw new InvalidOperationException("セルとして、上位とつないでいません。");

    private static IResult Json(JsonObject json) => HostEndpoints.Json(json, StatusCodes.Status200OK);
}
