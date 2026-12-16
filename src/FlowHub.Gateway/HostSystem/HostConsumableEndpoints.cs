using FlowHub.HostLink.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace FlowHub.Gateway.HostSystem;

/// <summary>
/// 上位との連携の窓口（消耗品のスタンダード）を、上位からの HTTP の窓口へ渡す形。消耗品の搬送が上位と連携していなければ、窓口は「連携していない」と断る。
/// </summary>
public abstract record HostConsumableWindow
{
    private HostConsumableWindow()
    {
    }

    /// <summary>消耗品の搬送は、上位と連携していない（インテグレーテッド）。</summary>
    public static HostConsumableWindow NotLinked { get; } = new NotLinkedWindow();

    /// <summary>消耗品の搬送は、上位と連携している（頼みと問い合わせを、この窓口へ渡す）。</summary>
    public static HostConsumableWindow LinkedTo(IHostConsumableLink link)
    {
        ArgumentNullException.ThrowIfNull(link);
        return new LinkedWindow(link);
    }

    internal sealed record NotLinkedWindow : HostConsumableWindow;

    internal sealed record LinkedWindow(IHostConsumableLink Link) : HostConsumableWindow;
}

/// <summary>
/// 消耗品の入れ物の搬送の頼みの HTTP の窓口（<c>/host/consumables/…</c>。docs/host-protocol.md「消耗品の入れ物の搬送（消耗品のスタンダード）」）。
/// ワークの搬送の頼みの窓口と同じ並び（transports、cancellations、removals、locations）で、運ぶものは入れ物（ID と種類）。
/// </summary>
internal static class HostConsumableEndpoints
{
    /// <summary>消耗品の入れ物の搬送の頼みの窓口を、<c>/host/consumables</c> の下に登録する（キーの確かめと、連携していないときの断りは、呼ぶ側のグループが行う）。</summary>
    public static void MapConsumableEndpoints(this RouteGroupBuilder group, HostConsumableWindow consumables, IGatewayAlerts alerts)
    {
        group.MapPost("/transports", (HttpRequest request, CancellationToken cancellationToken) =>
            HostEndpoints.ReceiveAsync(
                request, alerts, HostConsumableMessages.ParseTransportRequest,
                async (transport, token) => HostConsumableMessages.Answer(await Link(consumables).RequestTransportAsync(transport, token).ConfigureAwait(false)),
                cancellationToken));
        group.MapPost("/cancellations", (HttpRequest request, CancellationToken cancellationToken) =>
            HostEndpoints.ReceiveAsync(
                request, alerts, HostMessages.ParseCancellation,
                async (command, token) => HostMessages.CancelResult(await Link(consumables).CancelAsync(command, token).ConfigureAwait(false)),
                cancellationToken));
        group.MapPost("/removals", (HttpRequest request, CancellationToken cancellationToken) =>
            HostEndpoints.ReceiveAsync(
                request, alerts, HostConsumableMessages.ParseRemoval,
                async (container, token) => HostConsumableMessages.RemovalResult(await Link(consumables).ReportTakenOutAsync(container, token).ConfigureAwait(false)),
                cancellationToken));
        group.MapGet("/transports", () => HostEndpoints.Json(HostConsumableMessages.Transports(Link(consumables).Transports()), StatusCodes.Status200OK));
        group.MapGet("/locations", () => HostEndpoints.Json(HostConsumableMessages.Locations(Link(consumables).ContainerLocations()), StatusCodes.Status200OK));
    }

    /// <summary>上位との連携の窓口（消耗品。連携していなければ、手前のフィルターで断っているので、ここには来ない）。</summary>
    private static IHostConsumableLink Link(HostConsumableWindow consumables) =>
        consumables is HostConsumableWindow.LinkedWindow { Link: var link } ? link : throw new InvalidOperationException("消耗品の搬送は、上位と連携していません。");
}
