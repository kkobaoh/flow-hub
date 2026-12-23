using FlowHub.Identity.Contracts;
using FlowHub.Api.Composition.Screens;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.HostLink.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FlowHub.Api.Composition;

/// <summary>
/// 搬送の HTTP の窓口。画面ができたら、画面から呼ぶ。
/// </summary>
internal static class TransportEndpoints
{
    /// <param name="retryPermission">受け渡しの許可を断った搬送の、許可を頼み直す（消耗品の管理）。</param>
    /// <param name="cancelHeld">
    /// 待たせている上位の頼み（コネクテッド：まだ配車へ頼んでいないので、搬送の番号がない）を、コマンド ID で取りやめる（上位との連携が、取りやめて上位へ報告する）。
    /// </param>
    public static RouteGroupBuilder MapTransportEndpoints(
        this IEndpointRouteBuilder endpoints,
        IDispatchingService dispatching,
        IInterruptedTransports interrupted,
        Func<TransportId, CancellationToken, Task<PermissionRetryResult>> retryPermission,
        Func<HostCommandId, CancellationToken, Task<HostHeldCancelResult>> cancelHeld)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(dispatching);
        ArgumentNullException.ThrowIfNull(interrupted);
        ArgumentNullException.ThrowIfNull(retryPermission);
        ArgumentNullException.ThrowIfNull(cancelHeld);

        var group = endpoints.MapGroup("/transports").RequirePage(PermissionName.ViewTransports).RequireScreenCommand(PermissionName.TransportCancel);

        // 待たせている上位の頼みを取りやめる（現場の操作。パーミッションは、搬送の取りやめと同じ。docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」の 4）。
        // コマンド ID は、上位が付けた文字列なので、URL でなく中身に入れる（上位の窓口の取りやめと同じ）
        group.MapPost("/held/cancel", async (HeldCancelBody body, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(body.CommandId) || body.CommandId.Trim().Length > HostCommandId.MaxLength)
            {
                return Results.BadRequest(new { result = "invalid" }); // コマンド ID がないか、読めない（何も変えていない）
            }

            var result = await cancelHeld(new HostCommandId(body.CommandId), cancellationToken).ConfigureAwait(false);
            return Results.Json(new { result = ToText(result) });
        });

        // 搬送を取りやめる（割り当てたあとでも、AGV へのコマンドの単位で取りやめる）。取りやめたことは、割り当て前でもあとでも、配車がイベントで頼んだ側へ知らせる
        group.MapPost("/{id:long}/cancel", async (long id, CancellationToken cancellationToken) =>
        {
            var result = await dispatching.CancelAsync(new TransportId(id), TransportCancelScope.AnyStage, cancellationToken).ConfigureAwait(false);
            // 知らない搬送（忘れた搬送など）も、業務の断りとして 200 と result（上位の窓口と同じ形。2026-12-21）
            return Results.Json(new { result = CancelResultText(result) });
        });

        // 中断した搬送をやり直す・取りやめる（docs/domain/dispatching.md「中断した搬送のやり直しと取りやめ」）。
        // 上位の頼みの搬送（要求元が上位との連携）は、やり直しを断る（hostRequested。配車へは頼まない）：中断は上位へ報告してあり、上位の次の頼みを待つ。
        // 取りやめは受ける（取りやめたことは、配車の知らせで、上位へ報告する）。搬送の要求元は変わらないので、ここで読んで判断してよい
        group.MapPost("/{id:long}/retry", (long id, CancellationToken cancellationToken) =>
            HostRequestedTransports.Includes(new TransportId(id), interrupted.ListTransports())
                ? Task.FromResult(Results.Json(new { result = "hostRequested" }))
                : OnInterruptedAsync(() => interrupted.RetryInterruptedAsync(new TransportId(id), cancellationToken)));
        group.MapPost("/{id:long}/cancel-interrupted", (long id, CancellationToken cancellationToken) =>
            OnInterruptedAsync(() => interrupted.CancelInterruptedAsync(new TransportId(id), cancellationToken)));

        // 受け渡しの許可を断った搬送の、許可を頼み直す（docs/domain/consumables.md「許可を断ったあとの頼み直し」）
        group.MapPost("/{id:long}/retry-permission", async (long id, CancellationToken cancellationToken) =>
            Results.Json(await retryPermission(new TransportId(id), cancellationToken).ConfigureAwait(false) switch
            {
                PermissionGranted => new { result = "granted" },
                PermissionNotRefused => new { result = "notRefused" },
                PermissionNotNow notNow => (object)new { result = "notNow", reason = TransportRefusalView.ReadinessText(notNow.Readiness) },
                PermissionRefusedAgain again => (object)new { result = "refusedAgain", reason = TransportRefusalView.ReasonText(again.Reason), consumables = again.Consumables.Select(c => c.Value).ToArray() },
                var other => throw new InvalidOperationException($"知らない頼み直しの結果です：{other}"),
            }));
        return group;
    }

    /// <summary>待たせている上位の頼みの取りやめの、頼みの中身。</summary>
    private sealed record HeldCancelBody(string? CommandId);

    private static string ToText(HostHeldCancelResult result) => result switch
    {
        HostHeldCancelResult.Canceled => "canceled",
        HostHeldCancelResult.NotHeld => "notHeld",
        HostHeldCancelResult.UnknownCommand => "unknownCommand",
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, "知らない取りやめの結果です。"),
    };

    private static async Task<IResult> OnInterruptedAsync(Func<Task<InterruptedTransportResult>> run)
    {
        try
        {
            return Results.Json(new { result = ToText(await run().ConfigureAwait(false)) });
        }
        catch (InvalidOperationException)
        {
            return Results.Json(new { result = "notFound" }); // 知らない搬送（200 と result。2026-12-21）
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

    /// <summary>
    /// 画面へ返す、進んでいる搬送の取りやめの結果。上位の窓口の取りやめ（docs/host-protocol.md「2. 搬送を取りやめる」）と同じ言葉にする
    /// （<c>stoppingAfterTransfer</c>：受け渡しを終えてから止める、<c>completingTransport</c>：最後まで終えて完了にする）。
    /// 知らない搬送は <c>notFound</c>（業務の断りは 200 と result。2026-12-21）。
    /// </summary>
    internal static string CancelResultText(TransportCancelResult result) => result switch
    {
        TransportCancelResult.Canceled => "canceled",
        TransportCancelResult.Canceling => "stoppingAfterTransfer",
        TransportCancelResult.Completing => "completingTransport",
        TransportCancelResult.NotCancelable => "notCancelable",
        TransportCancelResult.UnknownTransport => "notFound",
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, "知らない取りやめの結果です。"),
    };
}
