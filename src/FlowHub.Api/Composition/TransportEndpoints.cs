using FlowHub.Identity.Contracts;
using FlowHub.Api.Composition.Screens;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FlowHub.Api.Composition;

/// <summary>
/// 搬送の HTTP の窓口。画面ができたら、画面から呼ぶ。
/// </summary>
internal static class TransportEndpoints
{
    /// <param name="onCanceled">
    /// 搬送を取りやめたあとに呼ぶ（上位と連携しているなら、上位へ報告する。配車は、割り当て前の取りやめを知らせてこないため）。
    /// </param>
    public static RouteGroupBuilder MapTransportEndpoints(
        this IEndpointRouteBuilder endpoints, DispatchingService dispatching, ConsumablesService consumables, Func<TransportId, CancellationToken, Task> onCanceled)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(dispatching);
        ArgumentNullException.ThrowIfNull(consumables);
        ArgumentNullException.ThrowIfNull(onCanceled);

        var group = endpoints.MapGroup("/transports").RequirePage(PermissionName.ViewTransports).RequireScreenCommand(PermissionName.TransportCancel);

        // 搬送を取りやめる（割り当てたあとでも、AGV へのコマンドの単位で取りやめる）
        group.MapPost("/{id:long}/cancel", async (long id, CancellationToken cancellationToken) =>
        {
            var result = await dispatching.CancelAsync(new TransportId(id), cancellationToken).ConfigureAwait(false);
            if (result == TransportCancelResult.Canceled)
            {
                await onCanceled(new TransportId(id), cancellationToken).ConfigureAwait(false);
            }

            return result == TransportCancelResult.UnknownTransport
                ? Results.NotFound() // 知らない搬送（忘れた搬送など）
                : Results.Json(new { result = ToText(result) });
        });

        // 中断した搬送をやり直す・取りやめる（docs/domain.md「中断した搬送のやり直しと取りやめ」）
        group.MapPost("/{id:long}/retry", (long id, CancellationToken cancellationToken) =>
            OnInterruptedAsync(() => dispatching.RetryInterruptedAsync(new TransportId(id), cancellationToken)));
        group.MapPost("/{id:long}/cancel-interrupted", (long id, CancellationToken cancellationToken) =>
            OnInterruptedAsync(() => dispatching.CancelInterruptedAsync(new TransportId(id), cancellationToken)));

        // 受け渡しの許可を断った搬送の、許可を頼み直す（docs/domain.md「許可を断ったあとの頼み直し」）
        group.MapPost("/{id:long}/retry-permission", async (long id, CancellationToken cancellationToken) =>
            Results.Json(await consumables.RetryTransferPermissionAsync(new TransportId(id), cancellationToken).ConfigureAwait(false) switch
            {
                PermissionGranted => new { result = "granted" },
                PermissionNotRefused => new { result = "notRefused" },
                PermissionNotNow notNow => (object)new { result = "notNow", reason = TransportRefusalView.ReadinessText(notNow.Readiness) },
                PermissionRefusedAgain again => (object)new { result = "refusedAgain", reason = TransportRefusalView.ReasonText(again.Reason), consumables = again.Consumables.Select(c => c.Value).ToArray() },
                var other => throw new InvalidOperationException($"知らない頼み直しの結果です：{other}"),
            }));
        return group;
    }

    private static async Task<IResult> OnInterruptedAsync(Func<Task<InterruptedTransportResult>> run)
    {
        try
        {
            return Results.Json(new { result = ToText(await run().ConfigureAwait(false)) });
        }
        catch (InvalidOperationException)
        {
            return Results.NotFound(); // 知らない搬送
        }
    }

    private static string ToText(InterruptedTransportResult result) => result switch
    {
        InterruptedTransportResult.Resumed => "resumed",
        InterruptedTransportResult.Canceled => "canceled",
        InterruptedTransportResult.Completed => "completed",
        InterruptedTransportResult.NotInterrupted => "notInterrupted",
        InterruptedTransportResult.CannotRetryDuringTransfer => "cannotRetryDuringTransfer",
        InterruptedTransportResult.AgvNotReady => "agvNotReady",
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, "知らない結果です。"),
    };

    private static string ToText(TransportCancelResult result) => result switch
    {
        TransportCancelResult.Canceled => "canceled",
        TransportCancelResult.Canceling => "canceling",
        TransportCancelResult.Completing => "completing",
        TransportCancelResult.NotCancelable => "notCancelable",
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, "知らない取りやめの結果です。"),
    };
}
