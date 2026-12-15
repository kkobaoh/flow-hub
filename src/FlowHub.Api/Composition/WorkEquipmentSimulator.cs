using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Simulator;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// ワークを扱う装置とローダーの仮の相手（本物との通信の形は未定。docs/domain/works.md「装置とのやり取り（ワーク）」「ローダーと入出庫」）。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>受け渡しの許可を受けたら、装置の受け渡しの待ち時間のあとに、許可のワークの ID を付けて完了を知らせる。</item>
/// <item>装置からワークを積み終えたら、その装置は「受け入れできる」を知らせる。</item>
/// <item>加工のリクエストは受け、加工の待ち時間のあとに「加工が終わった」を知らせる。</item>
/// <item>ローダーに出庫したワークは、取り出す待ち時間のあとに「取り出された」を知らせ、そのローダーは「出庫を受け入れできる」を知らせる。</item>
/// <item>起動したときは、ワークを扱う装置が「受け入れできる」、ローダーが「出庫を受け入れできる」を知らせる（重なっても1回とみなされる）。</item>
/// <item>設定の間隔（<see cref="SimulatorOptions.WorkEntryInterval"/>）ごとに、設定のあるローダーへ、置ける数に空きがあれば「入庫した」を知らせる（ID は記録にない通し番号。既定は入庫しない。ワークの搬送が上位と連携しているときは、出さない）。</item>
/// </list>
/// 知らせたあとは、組み立ての後始末（ためたイベントを届ける）を呼ぶ。知らせに失敗したら、ログに残して続ける。
/// 消耗品のシミュレーター（FlowHub.Simulator）は、ワークの管理を参照しない決まり（ContextRules）なので、組み立ての中に置く。
/// </remarks>
internal sealed partial class WorkEquipmentSimulator(SimulatorOptions options, TimeProvider timeProvider, ILogger<WorkEquipmentSimulator> logger)
    : ITransferGateway, IWorkProcessingGateway, IDisposable
{
    /// <summary>入庫を止める（組み立てを閉じるとき）。</summary>
    private readonly CancellationTokenSource _stopping = new();

    private readonly Lock _lock = new();

    /// <summary>待っている知らせと、知らせる時刻（時刻を手で進めるときに、知らせ終えるまで待つため）。</summary>
    private readonly Dictionary<Task, DateTimeOffset> _running = [];

    /// <summary>装置ごとの加工の時間（既定は設定の <see cref="SimulatorOptions.WorkProcessingDelay"/>）。</summary>
    private Func<DeviceSerialNumber, TimeSpan> _processingTime = _ => options.WorkProcessingDelay;

    /// <summary>ローダーごとの、出庫したワークを取り出すまでの時間（既定は設定の <see cref="SimulatorOptions.WorkTakeOutDelay"/>）。</summary>
    private Func<LoaderSerialNumber, TimeSpan> _takeOutTime = _ => options.WorkTakeOutDelay;

    /// <summary>入庫するワークの ID の通し番号（記録にある ID は飛ばす）。</summary>
    private int _nextEntry;
    private Targets? _targets;
    private Func<CancellationToken, Task> _afterNotified = _ => Task.CompletedTask;

    private sealed record Targets(ITransferDesk Transfers, IWorkLedger Ledger, IWorkSettings Settings);

    /// <summary>
    /// ワークの搬送のモード（既定はインテグレーテッド）。仮の相手の動きを、現場の回し方に合わせる：
    /// 上位と連携しているとき（スタンダード・コネクテッド）は、入庫を上位が受けるので、間隔ごとの「入庫した」を出さない（<see cref="EntersWorks"/>）。
    /// コネクテッドでは、上位が加工を頼むので、装置が、降ろし終えたら「加工が終わった」を知らせる（<see cref="HostDirectsProcessing"/>）。
    /// </summary>
    public HostLinkMode WorkMode { get; init; } = HostLinkMode.Integrated;

    /// <summary>
    /// 間隔ごとの「入庫した」を出す現場か（このシステムが入庫を受ける、インテグレーテッドだけ）。上位と連携しているときは、出さない
    /// （スタンダードでは捨てられ、コネクテッドでは、だれも運ばないワークの覚えがたまり続けるため。ワークの記録を作るのは、上位の頼み）。
    /// </summary>
    private bool EntersWorks => WorkMode switch
    {
        HostLinkMode.Integrated => true,
        HostLinkMode.Standard or HostLinkMode.Connected => false,
        _ => throw new InvalidOperationException($"決めていない値のモードです（{WorkMode}）。"),
    };

    /// <summary>
    /// 上位が加工を頼み、装置の知らせをこのシステムも受ける現場か（ワークのコネクテッド。このシステムは、加工のリクエストを出さない）。そうなら、装置は、ワークを降ろし終えたら、
    /// 上位が加工を頼んだものとして、加工の時間のあとに「加工が終わった」を知らせる（仮の上位は、装置に加工を頼まないので、仮の装置が代わりをする）。
    /// </summary>
    private bool HostDirectsProcessing => WorkMode switch
    {
        HostLinkMode.Connected => true,
        HostLinkMode.Integrated or HostLinkMode.Standard => false,
        _ => throw new InvalidOperationException($"決めていない値のモードです（{WorkMode}）。"),
    };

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

    /// <summary>
    /// 加工の時間と、取り出すまでの時間を、頼まれるたびに決める関数にする（構成を比べるシミュレーションで、ばらつきを持たせるため）。
    /// </summary>
    public void UseTimings(Func<DeviceSerialNumber, TimeSpan> processingTime, Func<LoaderSerialNumber, TimeSpan> takeOutTime)
    {
        ArgumentNullException.ThrowIfNull(processingTime);
        ArgumentNullException.ThrowIfNull(takeOutTime);
        _processingTime = processingTime;
        _takeOutTime = takeOutTime;
    }

    /// <summary>
    /// 知らせる時刻が来た知らせが、すべて終わるまで待つ。時刻を手で進めるとき（テスト、早送りのシミュレーション）に、進めたあとで呼ぶ。
    /// </summary>
    public async Task WhenIdleAsync()
    {
        // 知らせの中で次の知らせを足すことがあるので、時刻が来た知らせがなくなるまで繰り返す。まだ時刻が来ていない知らせは待たない
        while (true)
        {
            Task[] due;
            lock (_lock)
            {
                foreach (var done in _running.Keys.Where(task => task.IsCompleted).ToArray())
                {
                    _running.Remove(done);
                }

                var now = timeProvider.GetUtcNow();
                due = [.. _running.Where(r => r.Value <= now).Select(r => r.Key)];
            }

            if (due.Length == 0)
            {
                return;
            }

            await Task.WhenAll(due).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    public void Dispose()
    {
        _stopping.Cancel();
        _stopping.Dispose();
    }

    /// <summary>
    /// 設定の間隔ごとの入庫を始める（間隔が 0 以下なら、何もしない。上位と連携しているときも、何もしない：入庫は、上位が受ける）。
    /// </summary>
    /// <returns>入庫を始めたか。</returns>
    public bool StartEntries()
    {
        if (!EntersWorks || options.WorkEntryInterval <= TimeSpan.Zero)
        {
            return false;
        }

        _ = RunEntriesAsync(_stopping.Token);
        return true;
    }

    /// <summary>
    /// 1回ぶんの入庫：設定のあるローダーごとに、ローダーの上のワークが置ける数より少なければ、記録にない通し番号の ID で「入庫した」を知らせる。
    /// </summary>
    /// <returns>入庫したワークの数。</returns>
    internal async Task<int> EnterOnceAsync(CancellationToken cancellationToken)
    {
        var targets = Targets_;
        var entered = 0;
        foreach (var loader in targets.Settings.Loaders())
        {
            if (loader.Setting is not LoaderConfigured { Setting.Capacity: var capacity })
            {
                continue;
            }

            var serial = loader.Registration.SerialNumber;
            var works = targets.Ledger.Works();
            if (works.Count(w => w.Location is OnLoader { Loader: var at } && at == serial) >= capacity)
            {
                continue;
            }

            WorkId id;
            do
            {
                id = new WorkId(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"SIM-{++_nextEntry:D6}"));
            }
            while (works.Any(w => w.Id == id));

            await targets.Ledger.ReportEnteredAsync(serial, ReadWorkId.Of(id), cancellationToken).ConfigureAwait(false);
            entered++;
        }

        return entered;
    }

    private async Task RunEntriesAsync(CancellationToken stopping)
    {
        while (!stopping.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(options.WorkEntryInterval, timeProvider, stopping).ConfigureAwait(false);
                await EnterOnceAsync(stopping).ConfigureAwait(false);
                await _afterNotified(stopping).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stopping.IsCancellationRequested)
            {
                return; // 組み立てを閉じた
            }
            catch (Exception failure) when (failure is not OutOfMemoryException)
            {
                // 入庫の知らせに失敗しても、次の間隔で続ける（ログに残す）
                LogNotifyFailed(logger, "入庫", failure);
            }
        }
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
            else if (HostDirectsProcessing)
            {
                // 上位が加工を頼む現場：降ろし終えたら、上位が加工を頼んだものとして、加工の時間のあとに「加工が終わった」を知らせる
                await Later(work.Value, _processingTime(device), (t, ct) => t.Ledger.ReportProcessingFinishedAsync(device, work, ct)).ConfigureAwait(false);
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
                await Later(work.Value, _takeOutTime(loader), async (t, ct) =>
                {
                    await t.Ledger.ReportTakenOutAsync(loader, work, ct).ConfigureAwait(false);
                    await t.Ledger.ReportLoaderAcceptingAsync(loader, ct).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
        });

    public async Task<ProcessingAnswer> RequestProcessingAsync(DeviceSerialNumber device, WorkId work, DeviceDataName deviceData, CancellationToken cancellationToken)
    {
        await Later(work.Value, _processingTime(device), (targets, token) => targets.Ledger.ReportProcessingFinishedAsync(device, work, token)).ConfigureAwait(false);
        return ProcessingAnswer.Accepted;
    }

    private Targets Targets_ => _targets ?? throw new InvalidOperationException("ワークの装置とローダーの仮の相手の、知らせる先がつながっていません。");

    private Task Later(string subject, TimeSpan delay, Func<Targets, CancellationToken, Task> notify)
    {
        var targets = Targets_;
        lock (_lock)
        {
            _running[RunAsync(subject, delay, targets, notify)] = timeProvider.GetUtcNow() + delay;
        }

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
