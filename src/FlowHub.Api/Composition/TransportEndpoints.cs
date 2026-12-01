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
    public static RouteGroupBuilder MapTransportEndpoints(this IEndpointRouteBuilder endpoints, DispatchingService dispatching)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(dispatching);

        var group = endpoints.MapGroup("/transports").RequirePage("viewTransports").RequireScreenCommand("transportCancel");

        // 搬送を取りやめる（割り当てたあとでも、AGV へのコマンドの単位で取りやめる）
        group.MapPost("/{id:long}/cancel", async (long id, CancellationToken cancellationToken) =>
        {
            try
            {
                var result = await dispatching.CancelAsync(new TransportId(id), cancellationToken).ConfigureAwait(false);
                return Results.Json(new { result = ToText(result) });
            }
            catch (InvalidOperationException)
            {
                return Results.NotFound(); // 知らない搬送
            }
        });

        // 中断した搬送をやり直す・取りやめる（docs/domain.md「中断した搬送のやり直しと取りやめ」）
        group.MapPost("/{id:long}/retry", (long id, CancellationToken cancellationToken) =>
            OnInterruptedAsync(() => dispatching.RetryInterruptedAsync(new TransportId(id), cancellationToken)));
        group.MapPost("/{id:long}/cancel-interrupted", (long id, CancellationToken cancellationToken) =>
            OnInterruptedAsync(() => dispatching.CancelInterruptedAsync(new TransportId(id), cancellationToken)));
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
        _ => "notCancelable",
    };
}
