using FlowHub.Api.Composition.Screens;
using FlowHub.Identity.Contracts;
using FlowHub.Dispatching.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FlowHub.Api.Composition;

/// <summary>
/// システムの運転状態（停止とスタート）を切り替える HTTP の窓口。画面ができたら、画面から呼ぶ。
/// </summary>
internal static class SystemEndpoints
{
    /// <param name="onStopped">
    /// 画面から運転状態を停止にしたあとに呼ぶ（引数は、停止にする前にスタートしていたか）。上位と連携しているなら、スタートから停止に変わったときに上位へ報告し、
    /// インテグレーテッドで上位とつないでいるなら、人が止めたものとして覚える（もう停止だったときも。上位が止めたあとに人が停止を押したら、人が止めたものにする）。
    /// </param>
    /// <param name="hostLink">上位システムとの連携の様子（今のモードと、上位との通信が切れているか）を読む。</param>
    public static RouteGroupBuilder MapSystemEndpoints(this IEndpointRouteBuilder endpoints, DispatchingService dispatching, Func<bool, CancellationToken, Task> onStopped, Func<HostLinkScreenState> hostLink)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(dispatching);
        ArgumentNullException.ThrowIfNull(onStopped);
        ArgumentNullException.ThrowIfNull(hostLink);

        var group = endpoints.MapGroup("/system");
        group.MapGet("/status", () => Results.Json(new { state = dispatching.IsRunning ? "started" : "stopped" }))
            .RequireAuthorization(ScreenAuthorization.Ready);

        // 画面の頭に出す、上位システムとの連携の様子（運転状態と同じく、ログインしていれば読める。画面の更新は、SignalR の hostLink で届く）
        group.MapGet("/host-link", () => Results.Json(hostLink().ToStatus()))
            .RequireAuthorization(ScreenAuthorization.Ready);
        var commands = group.MapGroup("").RequirePage(PermissionName.ViewMap);
        commands.MapGroup("").RequireScreenCommand(PermissionName.SystemStart).MapPost("/start", async (CancellationToken cancellationToken) =>
        {
            return await dispatching.StartAsync(cancellationToken).ConfigureAwait(false) switch
            {
                // 業務の断りも、200 と result（上位の窓口と同じ形。docs/host-protocol.md「共通」。2026-12-21）
                OperationStartResult.Accepted => Results.Json(new { result = "started" }),
                OperationStartResult.MapPublishing => Results.Json(new { result = "mapPublishing" }),
                OperationStartResult.MapNeedsRepublish => Results.Json(new { result = "mapNeedsRepublish" }),
                OperationStartResult.MapNotPublished => Results.Json(new { result = "mapNotPublished" }),
                _ => throw new InvalidOperationException("未対応の運転開始結果です。"),
            };
        });
        commands.MapGroup("").RequireScreenCommand(PermissionName.SystemStop).MapPost("/stop", async (CancellationToken cancellationToken) =>
        {
            // もう停止だったかも添えて伝える（もう停止なら、上位へは報告しない。だれが止めたかは、人が止めたものにする）
            var wasRunning = dispatching.IsRunning;
            await dispatching.StopAsync(cancellationToken).ConfigureAwait(false);
            if (!dispatching.IsRunning)
            {
                await onStopped(wasRunning, cancellationToken).ConfigureAwait(false);
            }

            return Results.NoContent();
        });
        return group;
    }
}
