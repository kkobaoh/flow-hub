using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 装置とローダーの、ワークの受け渡しの仮の相手（本物の口は、作業計画の WK-9d-2 で作る）。許可を受けたら、装置の受け渡しの待ち時間のあとに、
/// 許可のワークの ID を付けて完了を知らせ、組み立ての後始末（ためたイベントを届ける）を呼ぶ。知らせに失敗したら、ログに残して続ける。
/// </summary>
/// <remarks>
/// 消耗品のシミュレーター（FlowHub.Simulator）は、ワークの管理を参照しない決まり（ContextRules）なので、組み立ての中に置く。
/// </remarks>
internal sealed partial class WorkTransferSimulator(TimeSpan delay, TimeProvider timeProvider, ILogger<WorkTransferSimulator> logger) : IWorkTransferGateway
{
    private IWorkTransfers? _target;
    private Func<CancellationToken, Task> _afterNotified = _ => Task.CompletedTask;

    /// <summary>完了を知らせる先と、知らせたあとの後始末をつなぐ（受け渡しの窓口は、この相手を受け取って作るので、あとからつなぐ）。</summary>
    public void Attach(IWorkTransfers target, Func<CancellationToken, Task> afterNotified)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(afterNotified);
        _target = target;
        _afterNotified = afterNotified;
    }

    public Task GrantDeviceTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, WorkId work, CancellationToken cancellationToken) =>
        Later(transport, work);

    public Task GrantLoaderTransferAsync(LoaderSerialNumber loader, TransportId transport, TransferSide side, WorkId work, CancellationToken cancellationToken) =>
        Later(transport, work);

    private Task Later(TransportId transport, WorkId work)
    {
        var target = _target ?? throw new InvalidOperationException("ワークの受け渡しの仮の相手の、知らせる先がつながっていません。");
        _ = RunAsync(target, transport, work);
        return Task.CompletedTask;
    }

    private async Task RunAsync(IWorkTransfers target, TransportId transport, WorkId work)
    {
        // 知らせの失敗で止まらないよう、例外を投げない待ち方で待ち、失敗はログに残して続ける
        var notifying = NotifyAfterAsync(target, transport, work);
        await notifying.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (notifying.Exception is { } failure)
        {
            LogNotifyFailed(logger, transport.ToString(), failure.InnerException ?? failure);
        }
    }

    private async Task NotifyAfterAsync(IWorkTransfers target, TransportId transport, WorkId work)
    {
        await Task.Delay(delay, timeProvider, CancellationToken.None).ConfigureAwait(false);
        await target.ReportTransferCompletedAsync(transport, work, CancellationToken.None).ConfigureAwait(false);
        await _afterNotified(CancellationToken.None).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ワークの受け渡しの仮の相手：搬送 {Transport} の完了を知らせられませんでした。")]
    private static partial void LogNotifyFailed(ILogger logger, string transport, Exception exception);
}
