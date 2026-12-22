using FlowHub.Dispatching.Application;
using FlowHub.HostLink.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// 運転状態を切り替えるポート（上位からのスタートと停止。<see cref="IHostOperationSwitch"/>）を、配車の運転状態の窓口につなぐ。
/// 上位からのスタートも、画面のスタートと同じ確かめ（マップが公開されているか、など）を通る。配車は、上位を知らない。
/// </summary>
internal sealed class DispatchingOperationSwitch(DispatchingService dispatching) : IHostOperationSwitch
{
    public bool IsRunning => dispatching.IsRunning;

    public async Task<HostStartResult> StartAsync(CancellationToken cancellationToken) =>
        await dispatching.StartAsync(cancellationToken).ConfigureAwait(false) switch
        {
            OperationStartResult.Accepted => HostStartResult.Accepted,
            OperationStartResult.MapPublishing => HostStartResult.MapPublishing,
            OperationStartResult.MapNeedsRepublish => HostStartResult.MapNeedsRepublish,
            OperationStartResult.MapNotPublished => HostStartResult.MapNotPublished,
            var unknown => throw new InvalidOperationException($"未対応の運転開始結果です（{unknown}）。"),
        };

    public Task StopAsync(CancellationToken cancellationToken) => dispatching.StopAsync(cancellationToken);
}
