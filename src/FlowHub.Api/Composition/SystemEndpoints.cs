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
    /// <param name="onStopped">運転状態を、スタートから停止にしたあとに呼ぶ（上位と連携しているなら、上位へ報告する）。</param>
    /// <param name="hostLink">上位システムとの連携の様子（今のモードと、上位との通信が切れているか）を読む。</param>
    public static RouteGroupBuilder MapSystemEndpoints(this IEndpointRouteBuilder endpoints, DispatchingService dispatching, Func<CancellationToken, Task> onStopped, Func<HostLinkScreenState> hostLink)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(dispatching);
        ArgumentNullException.ThrowIfNull(onStopped);
        ArgumentNullException.ThrowIfNull(hostLink);

        var group = endpoints.MapGroup("/system");
        group.MapGet("/status", () => Results.Json(new { state = dispatching.IsRunning ? "started" : "stopped" }))
            .RequireAuthorization(UserLoginEndpoints.Ready);

        // 画面の頭に出す、上位システムとの連携の様子（運転状態と同じく、ログインしていれば読める。画面の更新は、SignalR の hostLink で届く）
        group.MapGet("/host-link", () => Results.Json(hostLink().ToStatus()))
            .RequireAuthorization(UserLoginEndpoints.Ready);
        var commands = group.MapGroup("").RequirePage(PermissionName.ViewMap);
        commands.MapGroup("").RequireScreenCommand(PermissionName.SystemStart).MapPost("/start", async (CancellationToken cancellationToken) =>
        {
            return await dispatching.StartAsync(cancellationToken).ConfigureAwait(false) switch
            {
                OperationStartResult.Accepted => Results.NoContent(),
                OperationStartResult.MapPublishing => Results.Conflict(new { result = "mapPublishing" }),
                OperationStartResult.MapNeedsRepublish => Results.Conflict(new { result = "mapNeedsRepublish" }),
                OperationStartResult.MapNotPublished => Results.Conflict(new { result = "mapNotPublished" }),
                _ => throw new InvalidOperationException("未対応の運転開始結果です。"),
            };
        });
        commands.MapGroup("").RequireScreenCommand(PermissionName.SystemStop).MapPost("/stop", async (CancellationToken cancellationToken) =>
        {
            // もう停止なら、何も変わらないので、知らせない
            var wasRunning = dispatching.IsRunning;
            await dispatching.StopAsync(cancellationToken).ConfigureAwait(false);
            if (wasRunning && !dispatching.IsRunning)
            {
                await onStopped(cancellationToken).ConfigureAwait(false);
            }

            return Results.NoContent();
        });
        return group;
    }
}
