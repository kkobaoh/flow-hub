using FlowHub.Api.Composition.Screens;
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

// 上位との連携（ワーク）を、組み立てに組み込むかどうか。ワークの搬送のモードがスタンダードかコネクテッドのときだけ組み込む
// （docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」）。
// 組み込むときと組み込まないときの差し替え（ワークの受け渡しの作り方、装置とローダーの知らせの渡し先、画面の操作の断り方、購読の登録）を、型で表す。
// スタンダードとコネクテッドの違い（装置とローダーの知らせを受けて覚えるか、頼みを待たせるか）は、上位との連携の窓口が、開くときに渡したモードで持つ。

/// <summary>上位との連携（ワーク）を、組み立てに組み込むかどうか。</summary>
internal abstract class WorkHostLinkPart : IDisposable
{
    /// <summary>
    /// ワークの搬送のモードがスタンダードかコネクテッドのときだけ、上位との連携の窓口を開いて組み込む。
    /// </summary>
    /// <param name="createReports">上位へ報告を送るポートを作る（組み込むときだけ呼ぶ。設定した上位の URL へ送る本物か、仮の上位）。</param>
    /// <param name="open">上位へ報告を送るポートを受け取って、上位との連携の窓口を、そのモードで開く（組み込むときだけ呼ぶ）。</param>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値のモードのとき。</exception>
    public static async Task<WorkHostLinkPart> OpenAsync(HostLinkMode workMode, Func<IHostReportSink> createReports, Func<IHostReportSink, Task<HostWorkLinkService>> open)
    {
        ArgumentNullException.ThrowIfNull(createReports);
        ArgumentNullException.ThrowIfNull(open);
        switch (workMode)
        {
            case HostLinkMode.Integrated:
                return new NotLinked();
            case HostLinkMode.Standard or HostLinkMode.Connected:
                var reports = createReports();
                return new Linked(await open(reports).ConfigureAwait(false), reports);
            default:
                throw new ArgumentOutOfRangeException(nameof(workMode), workMode, "決めていない値のモードです。");
        }
    }

    /// <summary>
    /// 上位へ報告を送るポートを作る：設定した上位の URL へ HTTP で送る本物か、プロセスの中の仮の上位。
    /// </summary>
    /// <param name="callTimeout">上位の返事を待つ時間（外部との通信の決まりと同じ）。</param>
    /// <exception cref="ArgumentOutOfRangeException">報告を送らない（インテグレーテッド）とき。組み込まないので、ここには来ない。</exception>
    public static IHostReportSink CreateReports(HostReportRoute route, TimeSpan callTimeout, TimeProvider timeProvider) => route switch
    {
        HostReportRoute.Http { Url: var url } => new HttpHostReportSink(url, callTimeout, timeProvider),
        HostReportRoute.Simulated => new HostSimulator(),
        _ => throw new ArgumentOutOfRangeException(nameof(route), route, "上位へ報告を送る先がありません。"),
    };

    /// <summary>
    /// ローダーと装置を「ワークが使っている」の数え方を、ワークの搬送のモードから決める（ワークの管理は、モードを知らない。docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」）。
    /// インテグレーテッドは、予定も数える（戻る予定、行く予定）。上位と連携しているとき（スタンダード・コネクテッド）は、今そこにワークがあるものと、
    /// そこへ運んでいる途中だけを数える。
    /// </summary>
    /// <param name="onTheWayTo">上位の頼みの、まだ終わっていない搬送の搬送先（上位との連携の窓口から読む）。</param>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値のモードのとき。</exception>
    public static WorkUsageCounting UsageCountingFor(HostLinkMode workMode, Func<IReadOnlyCollection<WorkAcceptor>> onTheWayTo)
    {
        ArgumentNullException.ThrowIfNull(onTheWayTo);
        return workMode switch
        {
            HostLinkMode.Integrated => WorkUsageCounting.PresentAndPlanned,
            HostLinkMode.Standard or HostLinkMode.Connected => WorkUsageCounting.PresentAndOnTheWay(onTheWayTo),
            _ => throw new ArgumentOutOfRangeException(nameof(workMode), workMode, "決めていない値のモードです。"),
        };
    }

    /// <summary>
    /// 上位の頼みの、まだ終わっていない搬送の搬送先（待たせている頼みのものも。ワークの管理が「そこへ運んでいる途中」と数える）。組み込まなければ、ない。
    /// </summary>
    public abstract IReadOnlyCollection<WorkAcceptor> DestinationsOnTheWay();

    /// <summary>
    /// 画面から、待たせている上位の頼み（コネクテッド：まだ配車へ頼んでいない頼み）を取りやめる。取りやめたことは、上位へ報告する。
    /// 組み込まなければ、上位の頼みはないので、知らない頼み。
    /// </summary>
    public abstract Task<HostHeldCancelResult> CancelHeldAsync(HostCommandId command, CancellationToken cancellationToken);

    /// <summary>
    /// ワークの中身（段階、レシピ、サイズ、優先度、工程の数、装置の上の加工の段階）を、だれが持つか。上位と連携しているなら、上位（画面へ送らない。
    /// 扱うのは、ID と場所だけ。docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」の 2）。
    /// </summary>
    public abstract WorkContentsHolder WorkContents { get; }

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

    /// <summary>
    /// 装置とローダーの知らせ（入庫した、受け入れできる、加工が終わった、取り出された）を渡す先。上位と連携するなら、ワークの記録へは渡さない
    /// （スタンダードは受けずに捨て、コネクテッドは上位との連携が受けるだけ受けて覚える）。
    /// </summary>
    public abstract IWorkLedger EquipmentSignalsTo(IWorkLedger ledger);

    /// <summary>
    /// コネクテッドの見える化の読み元：装置とローダーの知らせから覚えた様子と、待たせている頼み（コネクテッドでなければ、何もない）。
    /// </summary>
    public abstract HostWorkWatchState Watch();

    /// <summary>タイマーの処理（先回りの見直し）で起きた例外を渡す口をつなぐ（ログと画面で知らせる）。</summary>
    public abstract void AttachTimerFailures(Func<string, Exception, Task> onFailure);

    /// <summary>上位との連携が購読するイベントを登録する。</summary>
    public abstract void Subscribe(EventSubscriptions subscriptions);

    /// <summary>報告を裏で送り終えたあとの、組み立ての後始末をつなぐ。</summary>
    public abstract void AttachAfterBackgroundWork(Func<CancellationToken, Task> afterBackgroundWork);

    /// <summary>運転状態を、画面で停止にした（配車は知らせてこないので、停止を受けた窓口が伝える）。</summary>
    public abstract Task NoticeOperationStoppedAsync(CancellationToken cancellationToken);

    public abstract void Dispose();

    /// <summary>組み込まない（インテグレーテッド：何をどこへ運ぶかは、このシステムが決める）。</summary>
    public sealed class NotLinked : WorkHostLinkPart
    {
        public override bool HostRoleOnScreen => true;

        public override WorkContentsHolder WorkContents => WorkContentsHolder.System;

        public override IReadOnlyCollection<WorkAcceptor> DestinationsOnTheWay() => [];

        public override Task<HostHeldCancelResult> CancelHeldAsync(HostCommandId command, CancellationToken cancellationToken) =>
            Task.FromResult(HostHeldCancelResult.UnknownCommand);

        public override HostWorkWindow Window => HostWorkWindow.NotLinked;

        public override HostConnectionState Connection => HostConnectionState.NotLinked;

        public override IReadOnlyDictionary<TransportId, WorkNumber> ActiveTrips() => new Dictionary<TransportId, WorkNumber>();

        public override WorkTransferService CreateTransfers(
            IWorkLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider, TimeSpan externalCallTimeout) =>
            FlowHub.Works.InMemoryWorks.CreateTransfers(ledger, desk, processing, dispatching, publisher, timeProvider, externalCallTimeout);

        public override IWorkLedger EquipmentSignalsTo(IWorkLedger ledger) => ledger;

        public override HostWorkWatchState Watch() => HostWorkWatchState.Nothing;

        public override void AttachTimerFailures(Func<string, Exception, Task> onFailure)
        {
            // タイマーがない
        }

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
    /// 組み込む（スタンダード・コネクテッド：上位の頼みで運ぶ）。上位の役割の操作は画面から受けず、装置とローダーの知らせは、ワークの記録へ渡さない
    /// （コネクテッドでは、上位との連携の窓口が、受けるだけ受けて覚える）。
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

        public override WorkContentsHolder WorkContents => WorkContentsHolder.Host;

        public override IReadOnlyCollection<WorkAcceptor> DestinationsOnTheWay() => _service.DestinationsOnTheWay();

        public override Task<HostHeldCancelResult> CancelHeldAsync(HostCommandId command, CancellationToken cancellationToken) =>
            _service.CancelHeldAsync(command, cancellationToken);

        public override HostWorkWindow Window => HostWorkWindow.LinkedTo(_service);

        public override HostConnectionState Connection => _service.Connected ? HostConnectionState.Connected : HostConnectionState.Disconnected;

        public override IReadOnlyDictionary<TransportId, WorkNumber> ActiveTrips() => _service.ActiveTrips();

        public override WorkTransferService CreateTransfers(
            IWorkLedger ledger, ITransferDesk desk, IWorkProcessingGateway processing, IDispatchingService dispatching, IEventPublisher publisher, TimeProvider timeProvider, TimeSpan externalCallTimeout) =>
            FlowHub.Works.InMemoryWorks.CreateTransfers(ledger, desk, processing, dispatching, publisher, timeProvider, new HostDirectedTransports(HostLinkTransports.WorkRequester), externalCallTimeout);

        public override IWorkLedger EquipmentSignalsTo(IWorkLedger ledger) => new WorkSignalsLeftToHost(ledger, _service);

        public override HostWorkWatchState Watch() => new(_service.EquipmentWatch(), _service.HeldBack()) { Timing = _service.TimingWatch() };

        public override void AttachTimerFailures(Func<string, Exception, Task> onFailure) => _service.AttachTimerFailures(onFailure);

        /// <summary>先回りを見直すタイマーの処理を、終えるまで待つ（テストと、時刻を手で進めるとき）。</summary>
        public Task WhenPrepositionIdleAsync() => _service.WhenPrepositionIdleAsync();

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
/// 装置とローダーの知らせを、ワークの記録へ渡さない包み（スタンダード・コネクテッド：加工のやり取りと、ローダーの入庫・取り出しは、上位が受ける。
/// docs/domain/host-link.md「ワークのモード」）。知らせは、上位との連携の窓口へ渡す：スタンダードでは受けずに捨て、コネクテッドでは受けるだけ受けて覚える
/// （どちらにするかは、窓口が、開くときのモードで決める）。知らせでない頼みと、読むだけのものは、そのままワークの記録へ渡す。
/// </summary>
/// <remarks>
/// 知らせの答えは、「扱わなかった」に当たるもの（ワークを扱わない相手、そのワークがない）を返す。ワークの記録は変えない。
/// </remarks>
/// <param name="ledger">ワークの記録。</param>
/// <param name="host">上位との連携の窓口の、装置とローダーの知らせを受ける口。</param>
internal sealed class WorkSignalsLeftToHost(IWorkLedger ledger, IHostEquipmentSignals host) : IWorkLedger
{
    public IReadOnlyList<WorkRecord> Works() => ledger.Works();

    public async Task<WorkEntryResult> ReportEnteredAsync(LoaderSerialNumber loader, ReadWorkId read, CancellationToken cancellationToken)
    {
        await host.ReportEnteredAsync(loader, read, cancellationToken).ConfigureAwait(false);
        return new EntryLoaderUnknown(loader);
    }

    /// <summary>上位が知らせたワークの記録は、装置の知らせではないので、そのまま渡す。</summary>
    public Task<DeviceEntryResult> ReportFoundOnDeviceAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken) =>
        ledger.ReportFoundOnDeviceAsync(device, work, cancellationToken);

    /// <summary>上位が知らせたワークの記録は、ローダーの知らせではないので、そのまま渡す。</summary>
    public Task<LoaderEntryResult> ReportFoundOnLoaderAsync(LoaderSerialNumber loader, WorkId work, CancellationToken cancellationToken) =>
        ledger.ReportFoundOnLoaderAsync(loader, work, cancellationToken);

    public async Task<SignalResult> ReportDeviceAcceptingAsync(DeviceSerialNumber device, CancellationToken cancellationToken)
    {
        await host.ReportDeviceAcceptingAsync(device, cancellationToken).ConfigureAwait(false);
        return SignalResult.NotWorkEquipment;
    }

    public async Task<SignalResult> ReportLoaderAcceptingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken)
    {
        await host.ReportLoaderAcceptingAsync(loader, cancellationToken).ConfigureAwait(false);
        return SignalResult.NotWorkEquipment;
    }

    public async Task<ProcessingFinishedResult> ReportProcessingFinishedAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken)
    {
        await host.ReportProcessingFinishedAsync(device, work, cancellationToken).ConfigureAwait(false);
        return ProcessingFinishedResult.WorkNotFound;
    }

    public async Task<TakenOutResult> ReportTakenOutAsync(LoaderSerialNumber loader, WorkId work, CancellationToken cancellationToken)
    {
        await host.ReportTakenOutAsync(loader, work, cancellationToken).ConfigureAwait(false);
        return TakenOutResult.WorkNotFound;
    }

    public Task<DesignationResult> DesignateAsync(WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken) =>
        ledger.DesignateAsync(work, recipe, size, priority, cancellationToken);

    public Task<DesignationResult> DesignateAsUpstreamAsync(WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken) =>
        ledger.DesignateAsUpstreamAsync(work, recipe, size, priority, cancellationToken);

    public Task<DesignationWithdrawal> WithdrawDesignationAsync(WorkId work, CancellationToken cancellationToken) => ledger.WithdrawDesignationAsync(work, cancellationToken);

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
