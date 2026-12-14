using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Application;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Composition;

// 上位との連携（ワーク）を、組み立てに組み込むかどうか。ワークの搬送のモードが段階1のときだけ組み込む
// （docs/domain.md「上位システムとの連携のモード（MCS とスタンドアロン）」）。
// 組み込むときと組み込まないときの差し替え（ワークの受け渡しの作り方、装置とローダーの知らせの渡し先、画面の操作の断り方、購読の登録）を、型で表す。

/// <summary>上位との連携（ワーク）を、組み立てに組み込むかどうか。</summary>
internal abstract class WorkHostLinkPart : IDisposable
{
    /// <summary>
    /// ワークの搬送のモードが段階1のときだけ、上位との連携の窓口を開いて組み込む。段階2は、まだ作っていない（起動のときに止めるので、ここには来ない）。
    /// </summary>
    /// <param name="open">上位へ報告を送るポートを受け取って、上位との連携の窓口を開く（組み込むときだけ呼ぶ）。</param>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値のモードか、まだ作っていない段階のとき。</exception>
    public static async Task<WorkHostLinkPart> OpenAsync(HostLinkMode workMode, Func<IHostReportSink, Task<HostWorkLinkService>> open)
    {
        ArgumentNullException.ThrowIfNull(open);
        switch (workMode)
        {
            case HostLinkMode.NotLinked:
                return new NotLinked();
            case HostLinkMode.Stage1:
                var reports = new RecordingHostReportSink();
                return new Linked(await open(reports).ConfigureAwait(false), reports);
            default:
                throw new ArgumentOutOfRangeException(nameof(workMode), workMode, "決めていない値のモードか、まだ作っていない段階です。");
        }
    }

    /// <summary>上位の役割の操作（レシピの編集、入庫の指定、優先度の変更、加工のリクエストの出し直し）を、画面から受けるか。</summary>
    public abstract bool HostRoleOnScreen { get; }

    /// <summary>上位の頼みで運んでいる搬送と、運んでいるワーク（変わらない内部の番号。画面の AGV と搬送の一覧に出す）。</summary>
    public abstract IReadOnlyDictionary<TransportId, WorkNumber> ActiveTrips();

    /// <summary>ワークの受け渡しの窓口を作る（上位と連携するなら、上位の頼みの搬送の受け渡しも扱う）。</summary>
    public abstract WorkTransferService CreateTransfers(
        IWorkLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider, TimeSpan externalCallTimeout);

    /// <summary>装置とローダーの知らせ（入庫した、受け入れできる、加工が終わった、取り出された）を渡す先。上位と連携するなら、受けずに捨てる。</summary>
    public abstract IWorkLedger EquipmentSignalsTo(IWorkLedger ledger);

    /// <summary>上位との連携が購読するイベントを登録する。</summary>
    public abstract void Subscribe(EventSubscriptions subscriptions);

    /// <summary>報告を裏で送り終えたあとの、組み立ての後始末をつなぐ。</summary>
    public abstract void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterBackgroundWork);

    /// <summary>割り当て前の搬送を、画面で取りやめた（配車は知らせてこないので、取りやめを受けた窓口が伝える）。</summary>
    public abstract Task NoticeCanceledBeforeAssignmentAsync(TransportId transport, CancellationToken cancellationToken);

    /// <summary>運転状態を、画面で停止にした（配車は知らせてこないので、停止を受けた窓口が伝える）。</summary>
    public abstract Task NoticeOperationStoppedAsync(CancellationToken cancellationToken);

    public abstract void Dispose();

    /// <summary>組み込まない（連携しない：何をどこへ運ぶかは、このシステムが決める）。</summary>
    public sealed class NotLinked : WorkHostLinkPart
    {
        public override bool HostRoleOnScreen => true;

        public override IReadOnlyDictionary<TransportId, WorkNumber> ActiveTrips() => new Dictionary<TransportId, WorkNumber>();

        public override WorkTransferService CreateTransfers(
            IWorkLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider, TimeSpan externalCallTimeout) =>
            FlowHub.Works.InMemoryWorks.CreateTransfers(ledger, desk, processing, dispatching, publisher, timeProvider, externalCallTimeout);

        public override IWorkLedger EquipmentSignalsTo(IWorkLedger ledger) => ledger;

        public override void Subscribe(EventSubscriptions subscriptions)
        {
            // 上位との連携がないので、購読するものがない
        }

        public override void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterBackgroundWork)
        {
            // 裏で送るものがない
        }

        public override Task NoticeCanceledBeforeAssignmentAsync(TransportId transport, CancellationToken cancellationToken) => Task.CompletedTask;

        public override Task NoticeOperationStoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override void Dispose()
        {
            // 持っているものがない
        }
    }

    /// <summary>
    /// 組み込む（段階1：上位の頼みで運ぶ）。上位の役割の操作は画面から受けず、装置とローダーの知らせも受けない。
    /// </summary>
    /// <param name="service">上位との連携の窓口。</param>
    /// <param name="reports">上位へ報告を送るポートの、仮の実装（通信の形ができたら、本物に替える）。</param>
    public sealed class Linked(HostWorkLinkService service, RecordingHostReportSink reports) : WorkHostLinkPart
    {
        /// <summary>上位との連携の窓口（通信の形ができたら、外部との窓口がここへ頼みを渡す）。</summary>
        public IHostWorkLink Link => service;

        /// <summary>仮の上位に届いた報告。</summary>
        public RecordingHostReportSink Reports => reports;

        public override bool HostRoleOnScreen => false;

        public override IReadOnlyDictionary<TransportId, WorkNumber> ActiveTrips() => service.ActiveTrips();

        public override WorkTransferService CreateTransfers(
            IWorkLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider, TimeSpan externalCallTimeout) =>
            FlowHub.Works.InMemoryWorks.CreateTransfers(ledger, desk, processing, dispatching, publisher, timeProvider, new HostDirectedTransports(HostLinkTransports.WorkRequester), externalCallTimeout);

        public override IWorkLedger EquipmentSignalsTo(IWorkLedger ledger) => new WorkSignalsLeftToHost(ledger);

        public override void Subscribe(EventSubscriptions subscriptions) => HostLinkSubscriptions.Register(subscriptions, service);

        public override void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterBackgroundWork) => service.AttachAfterBackgroundWork(afterBackgroundWork);

        public override Task NoticeCanceledBeforeAssignmentAsync(TransportId transport, CancellationToken cancellationToken) =>
            service.NoticeCanceledBeforeAssignmentAsync(transport, cancellationToken);

        public override Task NoticeOperationStoppedAsync(CancellationToken cancellationToken) => service.NoticeOperationStoppedAsync(cancellationToken);

        public override void Dispose() => service.Dispose();
    }
}

/// <summary>
/// 上位へ報告を送るポートの、仮の実装：届いた報告を、新しいほうから決めた件数だけメモリーに覚える（上位との通信の形ができるまでの代わり）。
/// <see cref="Fail"/> にすると、届かない上位の代わりをする（報告は、帳面にたまる）。
/// </summary>
internal sealed class RecordingHostReportSink : IHostReportSink
{
    /// <summary>覚えておく件数。</summary>
    public const int Kept = 1000;

    private readonly Lock _lock = new();
    private readonly Queue<HostReport> _received = new();
    private int _attempts;

    /// <summary>届かないことにするか。</summary>
    public bool Fail { get; set; }

    /// <summary>送ろうとした回数（届かなかったものも）。</summary>
    public int Attempts => Volatile.Read(ref _attempts);

    /// <summary>届いた報告（届いた順。新しいほうから <see cref="Kept"/> 件まで）。</summary>
    public IReadOnlyList<HostReport> Received
    {
        get
        {
            lock (_lock)
            {
                return [.. _received];
            }
        }
    }

    public Task SendAsync(HostReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        Interlocked.Increment(ref _attempts);
        if (Fail)
        {
            throw new IOException("仮の上位に、届かないことにしてあります。");
        }

        lock (_lock)
        {
            _received.Enqueue(report);
            while (_received.Count > Kept)
            {
                _received.Dequeue();
            }
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// 装置とローダーの知らせを受けずに捨てる、ワークの記録の包み（段階1：加工のやり取りと、ローダーの入庫・取り出しは、上位が受ける。
/// docs/domain.md「ワークの段階」）。知らせでない頼みと、読むだけのものは、そのまま渡す。
/// </summary>
/// <remarks>
/// 知らせの答えは、「扱わなかった」に当たるもの（ワークを扱わない相手、そのワークがない）を返す。記録は変えない。
/// </remarks>
internal sealed class WorkSignalsLeftToHost(IWorkLedger ledger) : IWorkLedger
{
    public IReadOnlyList<WorkRecord> Works() => ledger.Works();

    public Task<WorkEntryResult> ReportEnteredAsync(LoaderSerialNumber loader, ReadWorkId read, CancellationToken cancellationToken) =>
        Task.FromResult<WorkEntryResult>(new EntryLoaderUnknown(loader));

    /// <summary>上位が知らせたワークの記録は、装置の知らせではないので、そのまま渡す。</summary>
    public Task<DeviceEntryResult> ReportFoundOnDeviceAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken) =>
        ledger.ReportFoundOnDeviceAsync(device, work, cancellationToken);

    public Task<SignalResult> ReportDeviceAcceptingAsync(DeviceSerialNumber device, CancellationToken cancellationToken) => Task.FromResult(SignalResult.NotWorkEquipment);

    public Task<SignalResult> ReportLoaderAcceptingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken) => Task.FromResult(SignalResult.NotWorkEquipment);

    public Task<ProcessingFinishedResult> ReportProcessingFinishedAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken) =>
        Task.FromResult(ProcessingFinishedResult.WorkNotFound);

    public Task<TakenOutResult> ReportTakenOutAsync(LoaderSerialNumber loader, WorkId work, CancellationToken cancellationToken) => Task.FromResult(TakenOutResult.WorkNotFound);

    public Task<DesignationResult> DesignateAsync(WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken) =>
        ledger.DesignateAsync(work, recipe, size, priority, cancellationToken);

    public Task<WorkChangeResult> ChangePriorityAsync(WorkId work, WorkPriority priority, CancellationToken cancellationToken) => ledger.ChangePriorityAsync(work, priority, cancellationToken);

    public Task<WorkChangeResult> ReplaceTemporaryIdAsync(WorkId temporary, WorkId actual, CancellationToken cancellationToken) => ledger.ReplaceTemporaryIdAsync(temporary, actual, cancellationToken);

    public Task<WorkChangeResult> RemoveAsync(WorkId work, CancellationToken cancellationToken) => ledger.RemoveAsync(work, cancellationToken);

    public Task<LocationCorrectionResult> CorrectLocationAsync(WorkId work, WorkLocation location, int completedSteps, CancellationToken cancellationToken) =>
        ledger.CorrectLocationAsync(work, location, completedSteps, cancellationToken);

    public IReadOnlyList<AcceptanceSignal> Acceptances() => ledger.Acceptances();

    public IReadOnlyList<WorkReservation> Reservations() => ledger.Reservations();

    public Task<ReservationResult> ReserveAsync(WorkNumber work, WorkAcceptor acceptor, CancellationToken cancellationToken) => ledger.ReserveAsync(work, acceptor, cancellationToken);

    public Task ReleaseAsync(WorkNumber work, CancellationToken cancellationToken) => ledger.ReleaseAsync(work, cancellationToken);

    public IReadOnlyDictionary<WorkNumber, WorkId> RemovedWorks() => ledger.RemovedWorks();
}
