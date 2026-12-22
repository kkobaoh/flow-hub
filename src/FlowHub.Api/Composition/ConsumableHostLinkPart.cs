using FlowHub.Api.Composition.Screens;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.BuildingBlocks;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Gateway.HostSystem;
using FlowHub.HostLink.Application;
using FlowHub.HostLink.Contracts;
using FlowHub.Simulator;

namespace FlowHub.Api.Composition;

// 消耗品のスタンダード（入れ物の記録と、上位との連携の消耗品の窓口）を、組み立てに組み込むかどうか。消耗品の搬送のモードがスタンダードのときだけ組み込む
// （docs/domain/host-link.md「消耗品のスタンダード」）。組み込むときと組み込まないときの差し替え（上位からの窓口、画面の入れ物の一覧と現場の操作、購読の登録）を、型で表す。
// ワークの窓口（WorkHostLinkPart）と同じ形にし、報告の帳面（HostReporting）は分け合う。

/// <summary>消耗品のスタンダードを、組み立てに組み込むかどうか。</summary>
internal abstract class ConsumableHostLinkPart : IDisposable
{
    /// <summary>
    /// 消耗品の搬送のモードがスタンダードのときだけ、入れ物の記録と上位との連携の窓口（消耗品）を開いて組み込む。インテグレーテッドでは、何も組み込まない。
    /// </summary>
    /// <param name="reports">上位への報告の送り先と帳面（組み込むときだけ呼ぶ。ワークの窓口と分け合う。持ち主は組み立て）。</param>
    /// <param name="openLedger">入れ物の記録を開く（組み込むときだけ呼ぶ）。</param>
    /// <param name="openLink">報告の帳面と入れ物の記録を受け取って、上位との連携の窓口（消耗品）を開く（組み込むときだけ呼ぶ）。</param>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値のモードか、まだ作っていないモード（コネクテッド）のとき。</exception>
    public static async Task<ConsumableHostLinkPart> OpenAsync(
        HostLinkMode consumableMode,
        Func<HostReporting> reports,
        Func<Task<ContainerLedger>> openLedger,
        Func<HostReportChannel, ContainerLedger, Task<HostConsumableLinkService>> openLink)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(openLedger);
        ArgumentNullException.ThrowIfNull(openLink);
        switch (consumableMode)
        {
            case HostLinkMode.Integrated:
                return new NotLinked();
            case HostLinkMode.Standard:
                var shared = reports();
                var ledger = await openLedger().ConfigureAwait(false);
                return new Linked(ledger, await openLink(shared.Channel, ledger).ConfigureAwait(false), shared);
            default:
                throw new ArgumentOutOfRangeException(nameof(consumableMode), consumableMode, "消耗品の搬送で、組み込めるのはスタンダードとインテグレーテッドです。");
        }
    }

    /// <summary>上位からの HTTP の窓口へ渡す形（組み込まなければ、窓口は「連携していない」と断る）。</summary>
    public abstract HostWindow<IHostConsumableLink> Window { get; }

    /// <summary>上位との通信の様子（画面の頭に出す。組み込まなければ「連携していない」）。</summary>
    public abstract HostConnectionState Connection { get; }

    /// <summary>入れ物の記録（画面の入れ物の一覧に出す。組み込まなければ、ない）。</summary>
    public abstract IReadOnlyList<ContainerRecord> Containers();

    /// <summary>上位の頼みで運んでいる入れ物の搬送と、運んでいる入れ物（画面の搬送の一覧に出す）。</summary>
    public abstract IReadOnlyDictionary<TransportId, ContainerRecord> ActiveTrips();

    /// <summary>起動のときに、AGV の中にあったので所在不明にした入れ物（ログと画面で知らせる）。</summary>
    public abstract IReadOnlyList<ContainerRecord> LostOnRestart { get; }

    /// <summary>入れ物の記録と、上位との連携（消耗品）が購読するイベントを登録する。</summary>
    public abstract void Subscribe(IEventSubscriptions subscriptions);

    /// <summary>仮の上位を使っているなら、入れ物の頼みを渡す先と、頼みのあとの後始末をつなぐ（報告の帳面の後始末は、持ち主の組み立てがつなぐ）。</summary>
    public abstract void Attach(BackgroundWork background);

    /// <summary>画面の現場の操作（入れ物の所在を直す、取り除いた）の窓口を開く（組み込まなければ、開かない）。</summary>
    public abstract void MapEndpoints(IEndpointRouteBuilder endpoints, ILogger logger);

    /// <summary>運転状態を、画面で停止にした（ワークの窓口がないときだけ、この窓口が報告する）。</summary>
    /// <param name="wasRunning">停止にする前に、スタートしていたか（もう停止だったなら、報告しない）。</param>
    public abstract Task NoticeOperationStoppedAsync(bool wasRunning, CancellationToken cancellationToken);

    /// <summary>起動したときに、運転状態を停止にした（ワークの窓口がないときだけ、この窓口が全体の状態として報告する）。</summary>
    public abstract Task NoticeStoppedOnLaunchAsync(CancellationToken cancellationToken);

    public abstract void Dispose();

    /// <summary>組み込まない（インテグレーテッド：何を運ぶかは、このシステムの自動供給が決める）。</summary>
    public sealed class NotLinked : ConsumableHostLinkPart
    {
        public override HostWindow<IHostConsumableLink> Window => HostWindow.NotLinked<IHostConsumableLink>();

        public override HostConnectionState Connection => HostConnectionState.NotLinked;

        public override IReadOnlyList<ContainerRecord> Containers() => [];

        public override IReadOnlyDictionary<TransportId, ContainerRecord> ActiveTrips() => new Dictionary<TransportId, ContainerRecord>();

        public override IReadOnlyList<ContainerRecord> LostOnRestart => [];

        public override void Subscribe(IEventSubscriptions subscriptions)
        {
            // 入れ物の記録も上位との連携もないので、購読するものがない
        }

        public override void Attach(BackgroundWork background)
        {
            // 裏で動く処理がない
        }

        public override void MapEndpoints(IEndpointRouteBuilder endpoints, ILogger logger)
        {
            // 入れ物の現場の操作は、ない（消耗品の操作は、搬送計画の窓口：ToolPlanningPart）
        }

        public override Task NoticeOperationStoppedAsync(bool wasRunning, CancellationToken cancellationToken) => Task.CompletedTask;

        public override Task NoticeStoppedOnLaunchAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override void Dispose()
        {
            // 持っているものがない
        }
    }

    /// <summary>
    /// 組み込む（スタンダード：上位の頼みで、入れ物を1つずつの ID で運ぶ）。消耗品の上位の役割の画面と操作は出さず（搬送計画の窓口を開かない）、
    /// 現場の操作（入れ物の所在を直す、取り除いた）の窓口を開く。
    /// </summary>
    /// <param name="ledger">入れ物の記録。</param>
    /// <param name="service">上位との連携の窓口（消耗品）。</param>
    /// <param name="reports">上位への報告の送り先と帳面（ワークの窓口と分け合う。持ち主は組み立て）。</param>
    public sealed class Linked(ContainerLedger ledger, HostConsumableLinkService service, HostReporting reports) : ConsumableHostLinkPart
    {
        /// <summary>上位との連携の窓口（消耗品。外部との窓口が、ここへ頼みを渡す）。</summary>
        public IHostConsumableLink Link => service;

        /// <summary>入れ物の記録。</summary>
        public IContainerLedger Ledger => ledger;

        /// <summary>仮の上位（届いた報告を覚え、上位の代わりに頼みを出せる）。</summary>
        /// <exception cref="InvalidOperationException">仮の上位を使っていない（設定した上位の URL へ送っている）とき。</exception>
        public HostSimulator SimulatedHost => reports.SimulatedHost;

        /// <summary>裏で送っている報告を、送り終えるまで待つ（テストと、時刻を手で進めるとき）。</summary>
        public Task WhenReportsIdleAsync() => service.WhenReportsIdleAsync();

        public override void Attach(BackgroundWork background)
        {
            if (reports.Simulated)
            {
                reports.SimulatedHost.AttachConsumables(service, background.AfterWork);
            }
        }

        public override HostWindow<IHostConsumableLink> Window => HostWindow.LinkedTo<IHostConsumableLink>(service);

        public override HostConnectionState Connection => reports.Connection;

        public override IReadOnlyList<ContainerRecord> Containers() => ledger.Containers();

        public override IReadOnlyDictionary<TransportId, ContainerRecord> ActiveTrips()
        {
            var records = ledger.Containers().ToDictionary(c => c.Id);
            return service.ActiveTrips().Where(t => records.ContainsKey(t.Value)).ToDictionary(t => t.Key, t => records[t.Value]);
        }

        public override IReadOnlyList<ContainerRecord> LostOnRestart => ledger.LostOnRestart;

        public override void Subscribe(IEventSubscriptions subscriptions)
        {
            ContainerSubscriptions.Register(subscriptions, ledger);
            HostConsumableSubscriptions.Register(subscriptions, service);
        }

        public override void MapEndpoints(IEndpointRouteBuilder endpoints, ILogger logger) => endpoints.MapContainerEndpoints(ledger, logger);

        public override Task NoticeOperationStoppedAsync(bool wasRunning, CancellationToken cancellationToken) =>
            service.NoticeStoppedOnScreenAsync(wasRunning, cancellationToken); // もう停止だったなら、何も変わらないので、報告しない（窓口が決める）

        public override Task NoticeStoppedOnLaunchAsync(CancellationToken cancellationToken) => service.NoticeStoppedOnLaunchAsync(cancellationToken);

        /// <summary>窓口と記録を閉じる（報告の帳面と送り先は、組み立てが閉じる）。</summary>
        public override void Dispose()
        {
            service.Dispose();
            ledger.Dispose();
        }
    }
}
