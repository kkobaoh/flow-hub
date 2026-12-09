using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Simulator;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// ワークを扱う装置とローダーの仮の相手（本物との通信の形は未定。docs/domain.md「装置とのやり取り（ワーク）」「ローダーと入出庫」）。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>受け渡しの許可を受けたら、装置の受け渡しの待ち時間のあとに、許可のワークの ID を付けて完了を知らせる。</item>
/// <item>装置からワークを積み終えたら、その装置は「受け入れできる」を知らせる。</item>
/// <item>加工のリクエストは受け、加工の待ち時間のあとに「加工が終わった」を知らせる。</item>
/// <item>ローダーに出庫したワークは、取り出す待ち時間のあとに「取り出された」を知らせ、そのローダーは「出庫を受け入れできる」を知らせる。</item>
/// <item>起動したときは、ワークを扱う装置が「受け入れできる」、ローダーが「出庫を受け入れできる」を知らせる（重なっても1回とみなされる）。</item>
/// <item>入庫は、人が画面から行う形がまだないので、知らせない。</item>
/// </list>
/// 知らせたあとは、組み立ての後始末（ためたイベントを届ける）を呼ぶ。知らせに失敗したら、ログに残して続ける。
/// 消耗品のシミュレーター（FlowHub.Simulator）は、ワークの管理を参照しない決まり（ContextRules）なので、組み立ての中に置く。
/// </remarks>
internal sealed partial class WorkEquipmentSimulator(SimulatorOptions options, TimeProvider timeProvider, ILogger<WorkEquipmentSimulator> logger)
    : ITransferGateway, IWorkProcessingGateway
{
    private Targets? _targets;
    private Func<CancellationToken, Task> _afterNotified = _ => Task.CompletedTask;

    private sealed record Targets(ITransferDesk Transfers, IWorkLedger Ledger, IWorkSettings Settings);

    /// <summary>知らせる先と、知らせたあとの後始末をつなぐ（受け渡しの窓口は、この相手を受け取って作るので、あとからつなぐ）。</summary>
    public void Attach(ITransferDesk transfers, IWorkLedger ledger, IWorkSettings settings, Func<CancellationToken, Task> afterNotified)
    {
        ArgumentNullException.ThrowIfNull(transfers);
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(afterNotified);
        _targets = new Targets(transfers, ledger, settings);
        _afterNotified = afterNotified;
    }

    /// <summary>起動したときの知らせ（ワークを扱う装置の「受け入れできる」、ローダーの「出庫を受け入れできる」）。</summary>
    public async Task AnnounceReadyAsync(CancellationToken cancellationToken)
    {
        var targets = Targets_;
        foreach (var setting in targets.Settings.DeviceSettings())
        {
            await targets.Ledger.ReportDeviceAcceptingAsync(setting.Device, cancellationToken).ConfigureAwait(false);
        }

        foreach (var loader in targets.Settings.Loaders().Where(l => l.Setting is LoaderConfigured))
        {
            await targets.Ledger.ReportLoaderAcceptingAsync(loader.Registration.SerialNumber, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>ワークの受け渡しの許可（Equipment の受け渡しの窓口から）。装置かローダーかで分ける。</summary>
    /// <exception cref="ArgumentException">ワークの受け渡しでない中身のとき。</exception>
    public Task GrantTransferAsync(TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken) => (partner, contents) switch
    {
        (DeviceTransferPartner { SerialNumber: var device }, WorkTransferContents { Work: var work }) => GrantDeviceTransferAsync(device, transport, side, work),
        (LoaderTransferPartner { SerialNumber: var loader }, WorkTransferContents { Work: var work }) => GrantLoaderTransferAsync(loader, transport, side, work),
        _ => throw new ArgumentException($"ワークのシミュレーターで扱えない受け渡しです（{partner}、{contents}）。", nameof(contents)),
    };

    private Task GrantDeviceTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, WorkId work) =>
        Later(transport.ToString(), options.DeviceTransferDelay, async (targets, token) =>
        {
            await targets.Transfers.ReportTransferCompletedAsync(transport, side, new WorkTransferred(work), token).ConfigureAwait(false);
            await _afterNotified(token).ConfigureAwait(false); // 完了のイベントを届け終えてから、続きの知らせを出す
            if (side == TransferSide.Load)
            {
                // ワークを運び出したので、次のワークを受け入れられる
                await targets.Ledger.ReportDeviceAcceptingAsync(device, token).ConfigureAwait(false);
            }
        });

    private Task GrantLoaderTransferAsync(LoaderSerialNumber loader, TransportId transport, TransferSide side, WorkId work) =>
        Later(transport.ToString(), options.DeviceTransferDelay, async (targets, token) =>
        {
            await targets.Transfers.ReportTransferCompletedAsync(transport, side, new WorkTransferred(work), token).ConfigureAwait(false);
            await _afterNotified(token).ConfigureAwait(false); // 完了のイベントを届け終えてから、続きの知らせを出す
            if (side == TransferSide.Unload)
            {
                // 出庫したワークは、人があとで取り出す。取り出したら、次の出庫を受け入れられる
                await Later(work.Value, options.WorkTakeOutDelay, async (t, ct) =>
                {
                    await t.Ledger.ReportTakenOutAsync(loader, work, ct).ConfigureAwait(false);
                    await t.Ledger.ReportLoaderAcceptingAsync(loader, ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
        });

    public async Task<ProcessingAnswer> RequestProcessingAsync(DeviceSerialNumber device, WorkId work, DeviceDataName deviceData, CancellationToken cancellationToken)
    {
        await Later(work.Value, options.WorkProcessingDelay, (targets, token) => targets.Ledger.ReportProcessingFinishedAsync(device, work, token)).ConfigureAwait(false);
        return ProcessingAnswer.Accepted;
    }

    private Targets Targets_ => _targets ?? throw new InvalidOperationException("ワークの装置とローダーの仮の相手の、知らせる先がつながっていません。");

    private Task Later(string subject, TimeSpan delay, Func<Targets, CancellationToken, Task> notify)
    {
        var targets = Targets_;
        _ = RunAsync(subject, delay, targets, notify);
        return Task.CompletedTask;
    }

    private async Task RunAsync(string subject, TimeSpan delay, Targets targets, Func<Targets, CancellationToken, Task> notify)
    {
        // 知らせの失敗で止まらないよう、例外を投げない待ち方で待ち、失敗はログに残して続ける
        var notifying = NotifyAfterAsync(delay, targets, notify);
        await notifying.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (notifying.Exception is { } failure)
        {
            LogNotifyFailed(logger, subject, failure.InnerException ?? failure);
        }
    }

    private async Task NotifyAfterAsync(TimeSpan delay, Targets targets, Func<Targets, CancellationToken, Task> notify)
    {
        await Task.Delay(delay, timeProvider, CancellationToken.None).ConfigureAwait(false);
        await notify(targets, CancellationToken.None).ConfigureAwait(false);
        await _afterNotified(CancellationToken.None).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "ワークの装置とローダーの仮の相手：{Subject} の知らせを送れませんでした。")]
    private static partial void LogNotifyFailed(ILogger logger, string subject, Exception exception);
}
