using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Application;
using FlowHub.Gateway.HostSystem;
using FlowHub.HostLink.Contracts;
using FlowHub.Simulator;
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
    /// <param name="createReports">上位へ報告を送るポートを作る（組み込むときだけ呼ぶ。設定した上位の URL へ送る本物か、仮の上位）。</param>
    /// <param name="open">上位へ報告を送るポートを受け取って、上位との連携の窓口を開く（組み込むときだけ呼ぶ）。</param>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値のモードか、まだ作っていない段階のとき。</exception>
    public static async Task<WorkHostLinkPart> OpenAsync(HostLinkMode workMode, Func<IHostReportSink> createReports, Func<IHostReportSink, Task<HostWorkLinkService>> open)
    {
        ArgumentNullException.ThrowIfNull(createReports);
        ArgumentNullException.ThrowIfNull(open);
        switch (workMode)
        {
            case HostLinkMode.NotLinked:
                return new NotLinked();
            case HostLinkMode.Stage1:
                var reports = createReports();
                return new Linked(await open(reports).ConfigureAwait(false), reports);
            default:
                throw new ArgumentOutOfRangeException(nameof(workMode), workMode, "決めていない値のモードか、まだ作っていない段階です。");
        }
    }

    /// <summary>
    /// 上位へ報告を送るポートを作る：設定した上位の URL へ HTTP で送る本物か、プロセスの中の仮の上位。
    /// </summary>
    /// <param name="callTimeout">上位の返事を待つ時間（外部との通信の決まりと同じ）。</param>
    /// <exception cref="ArgumentOutOfRangeException">報告を送らない（上位と連携しない）とき。組み込まないので、ここには来ない。</exception>
    public static IHostReportSink CreateReports(HostReportRoute route, TimeSpan callTimeout, TimeProvider timeProvider) => route switch
    {
        HostReportRoute.Http { Url: var url } => new HttpHostReportSink(url, callTimeout, timeProvider),
        HostReportRoute.Simulated => new HostSimulator(),
        _ => throw new ArgumentOutOfRangeException(nameof(route), route, "上位へ報告を送る先がありません。"),
    };

    /// <summary>上位の役割の操作（レシピの編集、入庫の指定、優先度の変更、加工のリクエストの出し直し）を、画面から受けるか。</summary>
    public abstract bool HostRoleOnScreen { get; }

    /// <summary>上位からの HTTP の窓口へ渡す形（組み込まなければ、窓口は「連携していない」と断る）。</summary>
    public abstract HostWorkWindow Window { get; }

    /// <summary>上位との通信の様子（画面の頭に出す。組み込まなければ「連携していない」）。</summary>
    public abstract HostConnectionState Connection { get; }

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

    /// <summary>運転状態を、画面で停止にした（配車は知らせてこないので、停止を受けた窓口が伝える）。</summary>
    public abstract Task NoticeOperationStoppedAsync(CancellationToken cancellationToken);

    public abstract void Dispose();

    /// <summary>組み込まない（連携しない：何をどこへ運ぶかは、このシステムが決める）。</summary>
    public sealed class NotLinked : WorkHostLinkPart
    {
        public override bool HostRoleOnScreen => true;

        public override HostWorkWindow Window => HostWorkWindow.NotLinked;

        public override HostConnectionState Connection => HostConnectionState.NotLinked;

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
    /// <param name="reports">上位へ報告を送るポート（設定した上位の URL へ送る本物か、仮の上位）。</param>
    public sealed class Linked : WorkHostLinkPart
    {
        private readonly HostWorkLinkService _service;
        private readonly IHostReportSink _reports;

        public Linked(HostWorkLinkService service, IHostReportSink reports)
        {
            ArgumentNullException.ThrowIfNull(service);
            ArgumentNullException.ThrowIfNull(reports);
            _service = service;
            _reports = reports;
        }

        /// <summary>上位との連携の窓口（外部との窓口が、ここへ頼みを渡す）。</summary>
        public IHostWorkLink Link => _service;

        /// <summary>仮の上位（届いた報告を覚え、上位の代わりに頼みを出せる）。</summary>
        /// <exception cref="InvalidOperationException">仮の上位を使っていない（設定した上位の URL へ送っている）とき。</exception>
        public HostSimulator SimulatedHost => _reports as HostSimulator ?? throw new InvalidOperationException("仮の上位を使っていません（設定の Simulator:UseHost）。");

        /// <summary>裏で送っている報告を、送り終えるまで待つ（テストと、時刻を手で進めるとき）。</summary>
        public Task WhenReportsIdleAsync() => _service.WhenReportsIdleAsync();

        /// <summary>仮の上位を使っているなら、頼みを渡す先と、頼みのあとの後始末をつなぐ。</summary>
        public void AttachSimulatedHost(Func<CancellationToken, Task> afterWork)
        {
            if (_reports is HostSimulator simulator)
            {
                simulator.Attach(_service, afterWork);
            }
        }

        public override bool HostRoleOnScreen => false;

        public override HostWorkWindow Window => HostWorkWindow.LinkedTo(_service);

        public override HostConnectionState Connection => _service.Connected ? HostConnectionState.Connected : HostConnectionState.Disconnected;

        public override IReadOnlyDictionary<TransportId, WorkNumber> ActiveTrips() => _service.ActiveTrips();

        public override WorkTransferService CreateTransfers(
            IWorkLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider, TimeSpan externalCallTimeout) =>
            FlowHub.Works.InMemoryWorks.CreateTransfers(ledger, desk, processing, dispatching, publisher, timeProvider, new HostDirectedTransports(HostLinkTransports.WorkRequester), externalCallTimeout);

        public override IWorkLedger EquipmentSignalsTo(IWorkLedger ledger) => new WorkSignalsLeftToHost(ledger);

        public override void Subscribe(EventSubscriptions subscriptions) => HostLinkSubscriptions.Register(subscriptions, _service);

        public override void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterBackgroundWork) => _service.AttachAfterBackgroundWork(afterBackgroundWork);

        public override Task NoticeOperationStoppedAsync(CancellationToken cancellationToken) => _service.NoticeOperationStoppedAsync(cancellationToken);

        public override void Dispose()
        {
            _service.Dispose(); // 先に、報告を送るのを止める
            (_reports as IDisposable)?.Dispose();
        }
    }
}

/// <summary>上位との通信の様子（画面の頭に出す）。</summary>
internal enum HostConnectionState
{
    /// <summary>上位と連携していない（切れているかを、見ていない）。</summary>
    NotLinked,

    /// <summary>上位へ報告が届いている（最後に送ろうとしたとき。まだ送っていなければ、届いているものとする）。</summary>
    Connected,

    /// <summary>上位との通信が切れている（報告か、中身のない確かめが届かなかった）。</summary>
    Disconnected,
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

    public Task<LocationCorrectionResult> CorrectPlaceAsync(WorkId work, WorkAcceptor place, CancellationToken cancellationToken) =>
        ledger.CorrectPlaceAsync(work, place, cancellationToken);

    public IReadOnlyList<AcceptanceSignal> Acceptances() => ledger.Acceptances();

    public IReadOnlyList<WorkReservation> Reservations() => ledger.Reservations();

    public Task<ReservationResult> ReserveAsync(WorkNumber work, WorkAcceptor acceptor, CancellationToken cancellationToken) => ledger.ReserveAsync(work, acceptor, cancellationToken);

    public Task ReleaseAsync(WorkNumber work, CancellationToken cancellationToken) => ledger.ReleaseAsync(work, cancellationToken);

    public IReadOnlyDictionary<WorkNumber, WorkId> RemovedWorks() => ledger.RemovedWorks();
}
