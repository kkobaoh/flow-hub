using FlowHub.HostLink.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FlowHub.Gateway.HostSystem;

/// <summary>
/// 消耗品の入れ物の搬送の頼みの HTTP の窓口（<c>/host/consumables/…</c>。docs/host-protocol.md「消耗品の入れ物の搬送（消耗品のスタンダード）」）。
/// ワークの搬送の頼みの窓口と同じ並び（transports、cancellations、removals、locations）で、運ぶものは入れ物（ID と種類）。
/// </summary>
internal static class HostConsumableEndpoints
{
    /// <summary>消耗品の入れ物の搬送の頼みの窓口を、<c>/host/consumables</c> の下に登録する（キーの確かめと、連携していないときの断りは、呼ぶ側のグループが行う）。</summary>
    public static void MapConsumableEndpoints(this RouteGroupBuilder group, HostWindow<IHostConsumableLink> consumables, IGatewayAlerts alerts)
    {
        group.MapPost("/transports", (HttpRequest request, CancellationToken cancellationToken) =>
            HostEndpoints.ReceiveAsync(
                request, alerts, HostConsumableMessages.ParseTransportRequest,
                async (transport, token) => HostConsumableMessages.Answer(await consumables.Link.RequestTransportAsync(transport, token).ConfigureAwait(false)),
                cancellationToken));
        group.MapPost("/cancellations", (HttpRequest request, CancellationToken cancellationToken) =>
            HostEndpoints.ReceiveAsync(
                request, alerts, HostMessages.ParseCancellation,
                async (command, token) => HostMessages.CancelResult(await consumables.Link.CancelAsync(command, token).ConfigureAwait(false)),
                cancellationToken));
        group.MapPost("/removals", (HttpRequest request, CancellationToken cancellationToken) =>
            HostEndpoints.ReceiveAsync(
                request, alerts, HostConsumableMessages.ParseRemoval,
                async (container, token) => HostConsumableMessages.RemovalResult(await consumables.Link.ReportTakenOutAsync(container, token).ConfigureAwait(false)),
                cancellationToken));
        group.MapGet("/transports", () => HostEndpoints.Json(HostConsumableMessages.Transports(consumables.Link.Transports()), StatusCodes.Status200OK));
        group.MapGet("/locations", () => HostEndpoints.Json(HostConsumableMessages.Locations(consumables.Link.ContainerLocations()), StatusCodes.Status200OK));
    }
}
