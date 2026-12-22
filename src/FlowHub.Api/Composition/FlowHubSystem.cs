using FlowHub.Api.Observability;
using FlowHub.PathPlanning;
using FlowHub.Routing;
using FlowHub.Api.Composition.Screens;
using FlowHub.Api.Database;
using FlowHub.Api.InitialData;
using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Infrastructure;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Infrastructure;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Infrastructure;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;
using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;
using FlowHub.Notifications.Infrastructure;
using FlowHub.Simulator;
using FlowHub.ToolPlanning.Application;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Gateway.Agv;
using FlowHub.Gateway.HostSystem;
using FlowHub.Traffic.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;
using FlowHub.Equipment.Infrastructure;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Application;
using FlowHub.WorkPlanning.Application;
using FlowHub.WorkPlanning.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using FlowHub.Works.Infrastructure;

namespace FlowHub.Api.Composition;

/// <summary>
/// 各コンテキストの組み立て。起動するときに DB を開いて構成を読み、サービスを作って、購読をつなぐ。
/// </summary>
/// <remarks>
/// 起動したときは、運転状態を停止から始める（docs/domain/dispatching.md「システムの運転状態」）。
/// イベントは、処理（HTTP のリクエスト、シミュレーターの通知、交通整理のタイマー）を終えたあとにまとめて届け、
/// そのあとで画面へ様子を送る（<see cref="AfterWorkAsync"/>。後始末はここにまとめる）。
/// 装置・ステーション・上位システムとのやり取りは、本物の通信ができるまでシミュレーターで仮に実装する。
/// </remarks>
internal sealed partial class FlowHubSystem : IDisposable
{
    private readonly AgvEndpointOptions _agvEndpoints;
    private readonly IFirstAdministrator _firstAdministrator;
    private readonly TimeProvider _timeProvider;
    private readonly IMapEditor _map;
    private readonly MapValidationOptions _mapValidation;
    private volatile ScreenFeed? _screen;
    private readonly ILogger _logger;
    private HistoryPurger? _historyPurger;
    private IExternalPartners? _partners;
    private TransferDesk? _transferDesk;

    /// <summary>上位からの HTTP の窓口を守るキー（設定していなければ、窓口はすべて断る）。</summary>
    private IOperationLog? _operationLog;
    private HostAccessKey _hostKey = HostAccessKey.NotConfigured;

    /// <summary>上位システムとの連携の判定（種類ごとのモードと、ワークのインテグレーテッドで上位とつなぐか。起動のときの設定で決まる）。</summary>
    private HostLinkProfile _hostLinkProfile = new(new HostLinkModes(HostLinkMode.Integrated, HostLinkMode.Integrated), integratedWorkLinked: false);

    /// <summary>起動のときに、いつも開くコンテキストの DB（スキーマ名。死活監視の口で、つながるかを確かめる）。上位との連携の DB は、モードの印のために、どのモードでも開く。</summary>
    private static readonly string[] OpenedSchemas =
    [
        IdentityDatabase.Schema, MapDatabase.Schema, TrafficDatabase.Schema, DispatchingDatabase.Schema, EquipmentDatabase.Schema,
        ConsumablesDatabase.Schema, WorksDatabase.Schema, NotificationsDatabase.Schema, HostLinkDatabase.Schema,
    ];

    private FlowHubSystem(
        InProcessEvents events,
        TrafficService traffic,
        DispatchingService dispatching,
        ConsumablesService consumables,
        ToolPlanningPart toolPlanning,
        WorkPlanningPart workPlanning,
        WorkHostLinkPart workHostLink,
        ConsumableHostLinkPart consumableHostLink,
        IWorkSettings workSettings,
        IWorkLedger workLedger,
        INoticeBoard notices,
        INoticeSeenMarks seenMarks,
        IMapEditor map,
        MapValidationOptions mapValidation,
        MapPublisher mapPublisher,
        FleetCatalog fleet,
        AgvEndpointOptions agvEndpoints,
        TimeProvider timeProvider, IFirstAdministrator firstAdministrator, ILogger logger)
    {
        _logger = logger;
        SettingsRevisions = new SettingsRevisions(logger);
        Fleet = fleet;
        Events = events;
        Delivery = events;
        Traffic = traffic;
        Dispatching = dispatching;
        Consumables = consumables;
        ToolPlanning = toolPlanning;
        WorkPlanning = workPlanning;
        WorkHostLink = workHostLink;
        ConsumableHostLink = consumableHostLink;
        WorkSettings = workSettings;
        WorkLedger = workLedger;
        Notices = notices;
        SeenMarks = seenMarks;
        _map = map;
        _mapValidation = mapValidation;
        MapPublisher = mapPublisher;
        _agvEndpoints = agvEndpoints;
        _timeProvider = timeProvider;
        _firstAdministrator = firstAdministrator;
    }

    public InProcessEvents Events { get; }

    /// <summary>
    /// イベントを届ける側の口（後始末で届ける。手が空いたかも、ここで読む）。公開する側の口（<see cref="Events"/>）とは分ける。
    /// アウトボックスに替えるときは、ここを差し替える（R13。2026-12-21）。
    /// </summary>
    public IEventDelivery Delivery { get; }

    public TrafficService Traffic { get; }

    public DispatchingService Dispatching { get; }

    public ConsumablesService Consumables { get; }

    /// <summary>消耗品の搬送計画（消耗品の搬送のモードが「インテグレーテッド」のときだけ組み込む）。</summary>
    public ToolPlanningPart ToolPlanning { get; }

    /// <summary>ワークの設定（サイズ、フレームの種類）。</summary>
    public IWorkSettings WorkSettings { get; }

    /// <summary>ワークの記録（入庫と指定）。</summary>
    public IWorkLedger WorkLedger { get; }

    /// <summary>ワークの搬送計画（ワークの搬送のモードが「インテグレーテッド」のときだけ組み込む）。</summary>
    public WorkPlanningPart WorkPlanning { get; }

    /// <summary>上位との連携（ワーク。ワークの搬送が上位と連携しているとき＝モードがスタンダードかコネクテッドのときだけ組み込む）。</summary>
    internal WorkHostLinkPart WorkHostLink { get; }

    /// <summary>消耗品のスタンダード（入れ物の記録と、上位との連携の消耗品の窓口。消耗品の搬送のモードがスタンダードのときだけ組み込む）。</summary>
    internal ConsumableHostLinkPart ConsumableHostLink { get; }

    /// <summary>上位への報告の送り先と帳面（上位とつなぐ窓口があるときだけ開く。窓口で分け合い、ここが閉じる）。</summary>
    private HostReporting? _hostReporting;

    /// <summary>ワークの受け渡し（組み立てのときに付ける）。</summary>
    public WorkTransferService? WorkTransfers { get; private set; }

    /// <summary>AGV と AGV の種類の登録（交通整理と配車の両方の DB にまたがる）。</summary>
    internal FleetCatalog Fleet { get; }

    /// <summary>画面で直す設定の、タブごとの版（2人が同時に保存したら、あとを断る。docs/domain/system.md「設定を2人が同時に保存したとき」）。</summary>
    internal SettingsRevisions SettingsRevisions { get; }

    /// <summary>マップの下書きの検証と公開。</summary>
    internal MapPublisher MapPublisher { get; }

    /// <summary>画面で知らせるメッセージの置き場。</summary>
    public INoticeBoard Notices { get; }

    /// <summary>画面のメッセージを、ログインした人ごとにどこまで見たか。</summary>
    internal INoticeSeenMarks SeenMarks { get; }

    /// <summary>
    /// DB を開いて構成を読み、各コンテキストを組み立てる。
    /// </summary>
    /// <remarks>外の相手は、仮の相手の組（<see cref="SimulatedPartners"/>）にする。</remarks>
    public static Task<FlowHubSystem> StartAsync(
        FlowHubSettings settings, TimeProvider timeProvider, ILoggerFactory loggerFactory, CancellationToken cancellationToken) =>
        StartAsync(settings, timeProvider, loggerFactory, _ => { }, cancellationToken);

    /// <summary>
    /// DB を開いて構成を読み、各コンテキストを組み立てて起動する。<paramref name="subscribe"/> で、足したいイベントの購読（構成を比べるシミュレーションの数え上げ、
    /// テストの見張りなど）を登録する。購読の登録は起動のときだけで、起動を終えたら固める（あとから足すと例外。R13。2026-12-21）。
    /// コンテキストの購読は、ここではなく、コンテキストごとの Subscriptions.cs に書く。
    /// </summary>
    public static Task<FlowHubSystem> StartAsync(
        FlowHubSettings settings, TimeProvider timeProvider, ILoggerFactory loggerFactory, Action<IEventSubscriptions> subscribe, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        // 仮のワークの装置とローダーは、ワークの搬送のモードに合わせて動く：上位と連携しているときは、間隔ごとの「入庫した」を出さない（入庫は上位が受ける）。
        // コネクテッドでは、上位が装置に加工を頼む。仮の上位は頼まないので、仮の装置が、降ろし終えたら加工を始めたものとして「加工が終わった」を知らせる。
        // モードの設定が誤っているときは、このあとの確かめで起動を止めるので、仮の相手は作られない（ここでは、既定のインテグレーテッドを渡しておく）
        var workMode = settings.WorkHostLink is HostLinkModeSetting.Accepted { Mode: var accepted } ? accepted : HostLinkMode.Integrated;
        return StartAsync(settings, () => SimulatedPartners.Create(settings.Simulator, timeProvider, loggerFactory, workMode), timeProvider, loggerFactory, subscribe, cancellationToken);
    }

    /// <summary>
    /// DB を開いて構成を読み、各コンテキストを組み立てる。外の相手（装置・ステーション・上位システム・ワークの装置とローダー）は、渡した関数で作った組にする。
    /// </summary>
    /// <param name="createPartners">外の相手の組を作る（本物の通信ができたら、本物の組を作る関数に差し替える）。</param>
    /// <param name="subscribe">足したいイベントの購読を登録する（起動のときだけ）。</param>
    internal static async Task<FlowHubSystem> StartAsync(
        FlowHubSettings settings, Func<IExternalPartners> createPartners, TimeProvider timeProvider, ILoggerFactory loggerFactory, Action<IEventSubscriptions> subscribe, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(createPartners);
        ArgumentNullException.ThrowIfNull(subscribe);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        var database = settings.Database;
        void Configure(DbContextOptionsBuilder builder, string schema) => Databases.Configure(builder, database, schema);
        // PostgreSQL の作り替え（マイグレーション）は、起動では当てない（--migrate で当てる。下の EnsureUpToDateAsync で確かめ終えている）
        Task Initialize(DbContext context, CancellationToken token) =>
            database.Provider == DatabaseProvider.Sqlite ? Databases.InitializeAsync(context, database, token) : Task.CompletedTask;

        var logger = loggerFactory.CreateLogger<FlowHubSystem>();
        // 上位システムとの連携のモードが誤っていたら、何も始めずに止める（既定の「インテグレーテッド」では動かさない）
        var hostLink = HostLinkModeCheck.Require(settings.WorkHostLink, settings.ConsumableHostLink, logger);
        // インテグレーテッドで、上位とつなぐか（読めない値なら、同じく止める。スタンダード・コネクテッドでは、読まない）
        var workHost = WorkHostCheck.Require(hostLink, settings.WorkHost, logger);
        // 連携の判定（上位と連携しているか、上位とつないでいるか、報告を送るか）は、この型に聞く（モードを、あちこちで比べない）
        var profile = new HostLinkProfile(hostLink, workHost == WorkHostChoice.Linked);
        // 上位と連携するのに（インテグレーテッドで上位とつなぐときも）、報告を送る先の上位の URL か、窓口を守るキーがなければ、同じく何も始めずに止める
        var hostConnection = HostConnectionCheck.Require(hostLink, workHost, settings.HostConnection, settings.Simulator.UseHost, logger);
        // DB の作りがプログラムと合わなければ、DB に触らずに止める（docs/domain/system.md「版の更新と、DB の作り替え」）
        await DatabaseMigrations.EnsureUpToDateAsync(database, logger, cancellationToken).ConfigureAwait(false);
        var firstAdministrator = await IdentityDatabase.OpenAsync(b => Configure(b, IdentityDatabase.Schema), Initialize, settings.AdministratorIdleTimeout, cancellationToken).ConfigureAwait(false);
        var setupComplete = await firstAdministrator.IsSetupCompleteAsync(cancellationToken).ConfigureAwait(false);
        if (!setupComplete && !settings.HasSetupPassword)
        {
            LogMissingSetupPassword(logger);
            throw new InvalidOperationException(MissingSetupPassword);
        }

        var map = await MapDatabase.OpenAsync(b => Configure(b, MapDatabase.Schema), Initialize, cancellationToken).ConfigureAwait(false);
        var trafficStore = await TrafficDatabase.OpenAsync(b => Configure(b, TrafficDatabase.Schema), Initialize, cancellationToken).ConfigureAwait(false);
        var dispatchingStore = await DispatchingDatabase.OpenAsync(b => Configure(b, DispatchingDatabase.Schema), Initialize, cancellationToken).ConfigureAwait(false);
        // 装置の登録（Equipment）を先に開く。消耗品の管理は、装置の受け渡しパネルを、ここから読む
        // 受け渡しの相手との搬送がまだ終わっていないあいだは、受け渡しパネルを変えさせない（配車は、作ったあとでつなぐ）
        var transportEndpoints = new LateTransportEndpoints();
        var deviceRegistry = await EquipmentDatabase.OpenAsync(b => Configure(b, EquipmentDatabase.Schema), Initialize, transportEndpoints, cancellationToken).ConfigureAwait(false);
        var consumablesStore = await ConsumablesDatabase.OpenAsync(b => Configure(b, ConsumablesDatabase.Schema), Initialize, deviceRegistry, cancellationToken).ConfigureAwait(false);
        // イベントの届け先を先に作る（ワークの管理は、ローダーの登録と設定のずれを知らせる）。届けるのは、組み立て終えたあと
        var events = new InProcessEvents();
        var subscriptions = events.Subscriptions;
        var workSettings = await WorksDatabase.OpenAsync(b => Configure(b, WorksDatabase.Schema), Initialize, deviceRegistry, events, timeProvider, cancellationToken).ConfigureAwait(false);
        // ローダーと装置を「ワークが使っている」の数え方は、ワークの搬送のモードで決めて渡す（ワークの管理は、モードを知らない）。
        // 上位と連携しているときに数える「運んでいる途中の搬送先」は、あとで開く上位との連携の窓口から読む（開くまでは、ない）
        WorkHostLinkPart? openedWorkHostLink = null;
        var workUsage = WorkHostLinkPart.UsageCountingFor(hostLink.Work, () => Volatile.Read(ref openedWorkHostLink)?.DestinationsOnTheWay() ?? []);
        var workLedger = await WorksDatabase.OpenLedgerAsync(b => Configure(b, WorksDatabase.Schema), workSettings, events, timeProvider, workUsage, cancellationToken).ConfigureAwait(false);
        var notices = await NotificationsDatabase.OpenAsync(b => Configure(b, NotificationsDatabase.Schema), Initialize, timeProvider, settings.NoticeCapacity, cancellationToken).ConfigureAwait(false);
        var seenMarks = NotificationsDatabase.OpenSeenMarks(b => Configure(b, NotificationsDatabase.Schema), notices);
        // 前の起動とワークの搬送のモードが違えば、前のモードの知らせの覚えを捨てる（装置やローダーの知らせを受けはじめる前に。どのモードでも、上位との連携の DB に印を残す）
        var workModeChange = await HostLinkDatabase.SettleWorkModeAsync(
            b => Configure(b, HostLinkDatabase.Schema), Initialize, WorkModeMark.Of(hostLink.Work, workHost == WorkHostChoice.Linked), workLedger.ForgetAcceptancesAsync, cancellationToken).ConfigureAwait(false);
        await WarnWorkModeChangedAsync(workModeChange, WorkModeMark.Of(hostLink.Work, workHost == WorkHostChoice.Linked), notices, logger, cancellationToken).ConfigureAwait(false);
        if (settings.InitialDataPath is { } initialData)
        {
            await InitialDataSeeder.SeedIfEmptyAsync(initialData, map, trafficStore, dispatchingStore, deviceRegistry, consumablesStore, workSettings, settings.MapValidation, logger, cancellationToken).ConfigureAwait(false);
        }

        var partners = createPartners();

        // 受け渡しの窓口（Equipment）：許可を外の相手へ出し、完了を要求元へ届ける
        var transferDesk = InMemoryEquipment.CreateTransferDesk(partners.Transfers, events, timeProvider);

        var planning = settings.Planning with { ContactLossAfter = settings.AgvContactLoss.Timeout };
        var traffic = new TrafficService(map, events, timeProvider, new RoutePlanner(), new PrioritizedPlanner(timeProvider), trafficStore, planning, controlStatuses: trafficStore, autoRegistrations: trafficStore, travels: trafficStore);
        await WarnRejectedSettingAsync(settings.AgvContactLoss, notices, logger, cancellationToken).ConfigureAwait(false);
        var dispatching = new DispatchingService(traffic, map, events, timeProvider, dispatchingStore) { TransferOverdueAfter = settings.TransferOverdue.Timeout };
        transportEndpoints.Attach(dispatching);
        await WarnRejectedSettingAsync(settings.TransferOverdue, notices, logger, cancellationToken).ConfigureAwait(false);
        await RegisterAgvsAsync(traffic, trafficStore, dispatching, dispatchingStore, notices, logger, cancellationToken).ConfigureAwait(false);

        var consumables = new ConsumablesService(dispatching, transferDesk, partners.Stations, partners.Upstream, events, timeProvider, consumablesStore, consumablesStore, deviceRegistry, deviceRegistry, consumablesStore)
        {
            ExternalCallTimeout = settings.ExternalCallTimeout.Timeout,
            PickTimeout = settings.StationPickTimeout.Timeout,
            ReplenishmentOverdueAfter = settings.ReplenishmentOverdue.Timeout,
            PickRetryAfter = settings.StationPickRetry.Timeout,
            PlateAnswerTimeout = settings.PlateAnswerTimeout.Timeout,
        };
        await WarnRejectedSettingAsync(settings.PlateAnswerTimeout, notices, logger, cancellationToken).ConfigureAwait(false);
        foreach (var trafficTimeout in settings.TrafficTimeoutSettings)
        {
            await WarnRejectedSettingAsync(trafficTimeout, notices, logger, cancellationToken).ConfigureAwait(false);
        }

        await WarnUnusedKeysAsync(settings.UnusedKeys, notices, logger, cancellationToken).ConfigureAwait(false);
        await WarnRejectedSettingAsync(settings.ExternalCallTimeout, notices, logger, cancellationToken).ConfigureAwait(false);
        await WarnRejectedSettingAsync(settings.StationPickTimeout, notices, logger, cancellationToken).ConfigureAwait(false);
        await WarnRejectedSettingAsync(settings.StationPickRetry, notices, logger, cancellationToken).ConfigureAwait(false);
        await WarnRejectedSettingAsync(settings.ReplenishmentOverdue, notices, logger, cancellationToken).ConfigureAwait(false);
        var lostOnRestart = consumables.LoadConfiguration(await consumablesStore.LoadAsync(cancellationToken).ConfigureAwait(false));
        await WarnLostOnRestartAsync(lostOnRestart, notices, logger, cancellationToken).ConfigureAwait(false);
        await WarnPlatesLostOnRestartAsync(consumables.PlatesLostOnRestart, notices, logger, cancellationToken).ConfigureAwait(false);
        // 搬送計画は、その種類のモードが「インテグレーテッド」のときだけ組み込む（上位と連携する種類は、何を運ぶかを上位が決める）
        var toolPlanning = ToolPlanningPart.For(hostLink.Consumable, () => new ToolPlanningService(consumables, consumables, consumables, consumables, dispatching, events, timeProvider));
        var workPlanning = WorkPlanningPart.For(hostLink.Work, () => new WorkPlanningService(workLedger, workLedger, workSettings, deviceRegistry, dispatching, events, timeProvider));
        // 上位への報告の送り先と帳面は、上位とつなぐ窓口（ワークの搬送の頼みかセルとして、消耗品の搬送の頼み）があるときだけ、1つだけ開いて分け合う
        // （上位の URL は1つなので、どの窓口の報告も、1つにつながった連番で送る）
        HostReporting? hostReporting = null;
        if (hostConnection.Reports is not HostReportRoute.NoReports)
        {
            var sink = HostReporting.CreateSink(hostConnection.Reports, settings.ExternalCallTimeout.Timeout, timeProvider);
            hostReporting = new HostReporting(sink, await HostLinkDatabase.OpenReportsAsync(b => Configure(b, HostLinkDatabase.Schema), Initialize, sink, events, timeProvider, settings.HostReports, cancellationToken).ConfigureAwait(false));
        }

        HostReporting Reporting() => hostReporting ?? throw new InvalidOperationException("上位への報告の送り先を開いていません（上位とつなぐ窓口がないはずです）。");

        // 上位との連携（ワーク）は、ワークの搬送が上位と連携しているとき（モードがスタンダードかコネクテッドのとき）だけ組み込む（上位の頼みで運び、進み具合と所在の変化を上位へ報告する）
        // インテグレーテッドで上位とつなぐときは、セルとしての窓口を組み込む（上位から入庫の指定を受け、1台の装置として報告する。何を運ぶかは、このシステムが決めるまま）
        var workHostLink = await WorkHostLinkPart.OpenAsync(
            hostLink.Work,
            workHost,
            Reporting,
            channel => HostLinkDatabase.OpenAsync(b => Configure(b, HostLinkDatabase.Schema), Initialize, channel, workLedger, workLedger, workSettings, deviceRegistry, dispatching, dispatching, traffic, events, timeProvider, settings.HostPreposition, settings.HostHold, hostLink.Work, cancellationToken),
            channel => HostLinkDatabase.OpenCellAsync(b => Configure(b, HostLinkDatabase.Schema), Initialize, channel, workLedger, workLedger, workSettings, new DispatchingOperationSwitch(dispatching), traffic, events, timeProvider, cancellationToken)).ConfigureAwait(false);
        Volatile.Write(ref openedWorkHostLink, workHostLink);

        // 消耗品のスタンダードは、入れ物の記録と、上位との連携（消耗品）を組み込む（上位の頼みで、入れ物を1つずつの ID で運ぶ）。AGV の警報と運転の状態は、ワークの窓口があれば、ワークの窓口が報告する
        var consumableHostLink = await ConsumableHostLinkPart.OpenAsync(
            hostLink.Consumable,
            Reporting,
            () => ConsumablesDatabase.OpenContainerLedgerAsync(
                b => Configure(b, ConsumablesDatabase.Schema), Initialize, consumables, dispatching, transferDesk, events, timeProvider, HostLinkTransports.ConsumableRequester, settings.ExternalCallTimeout.Timeout, cancellationToken),
            (channel, ledger) => HostLinkDatabase.OpenConsumablesAsync(
                b => Configure(b, HostLinkDatabase.Schema),
                Initialize,
                channel,
                ledger,
                dispatching,
                traffic,
                timeProvider,
                workHostLink.ReportsSystemEvents ? HostSystemReporting.LeftToWorkLink : HostSystemReporting.Reports,
                cancellationToken)).ConfigureAwait(false);
        await WarnContainersLostOnRestartAsync(consumableHostLink.LostOnRestart, notices, logger, cancellationToken).ConfigureAwait(false);
        if (hostReporting is not null)
        {
            await WarnRejectedSettingAsync(settings.HostReportRetry, notices, logger, cancellationToken).ConfigureAwait(false);
            await WarnRejectedSettingAsync(settings.HostCheck, notices, logger, cancellationToken).ConfigureAwait(false);
            if (profile.WorkConnected)
            {
                await WarnRejectedSettingAsync(settings.HostPrepositionGiveUp, notices, logger, cancellationToken).ConfigureAwait(false);
                await WarnRejectedSettingAsync(settings.HostHoldLimit, notices, logger, cancellationToken).ConfigureAwait(false);
            }
        }

        // 上位とつながないインテグレーテッド（スタンドアロン）なのに、入庫の指定をするもとが「上位」：だれも指定できなくなるので、設定の誤りとして知らせ、画面で指定できるようにして動かす
        await WarnDesignationSourceWithoutHostAsync(profile, workHostLink, workSettings.DesignationSource(), notices, logger, cancellationToken).ConfigureAwait(false);

        var workTransfers = workHostLink.CreateTransfers(workLedger, transferDesk, partners.WorkProcessing, dispatching, events, timeProvider, settings.ExternalCallTimeout.Timeout);

        DispatchingSubscriptions.Register(subscriptions, dispatching);
        ConsumablesSubscriptions.Register(subscriptions, consumables);
        toolPlanning.Subscribe(subscriptions);
        workPlanning.Subscribe(subscriptions);
        workHostLink.Subscribe(subscriptions);
        consumableHostLink.Subscribe(subscriptions);
        WorksSubscriptions.Register(subscriptions, workTransfers);
        EquipmentSubscriptions.Register(subscriptions, transferDesk);
        var fleet = new FleetCatalog(trafficStore, dispatchingStore, traffic, dispatching, notices, () => CarrierTypes(consumables, workSettings), loggerFactory.CreateLogger<FleetCatalog>());
        await fleet.ReloadAsync(cancellationToken).ConfigureAwait(false);
        ApiSubscriptions.Register(subscriptions, loggerFactory, notices, fleet.ReloadAsync);
        ApiSubscriptions.RegisterHostLink(subscriptions, loggerFactory, notices);
        ApiSubscriptions.RegisterPartners(subscriptions, partners);
        // メトリクス（P2）：様子の数は読まれたときに各コンテキストの読み口から数え、起きたことの数はイベントで記録する
        var metrics = new FlowHubMetrics(dispatching.ListTransports, traffic.ListAgvs, hostReporting is null ? null : () => hostReporting.Channel.Pending.Count);
        ApiSubscriptions.RegisterMetrics(subscriptions, metrics);
        subscribe(subscriptions);
        events.Freeze(); // 登録は起動のときだけ（届けている途中に一覧が変わらないように。R13。2026-12-21）

        var mapPublisher = new MapPublisher(map, settings.MapValidation, traffic, dispatching, consumables, workSettings, loggerFactory.CreateLogger<MapPublisher>());
        var system = new FlowHubSystem(
            events, traffic, dispatching, consumables, toolPlanning, workPlanning, workHostLink, consumableHostLink, workSettings, workLedger, notices, seenMarks, map, settings.MapValidation, mapPublisher, fleet, settings.AgvEndpoints, timeProvider, firstAdministrator, logger);

        system._hostReporting = hostReporting;
        system._metrics = metrics;
        system.WorkTransfers = workTransfers;
        system._transferDesk = transferDesk;
        system._partners = partners;
        system._hostKey = hostConnection.Key;
        system._hostLinkProfile = profile;
        // 受け付けられるか（/health/ready）で、つながるかを確かめる DB。上位との連携の DB は、開いたときだけ（上位への報告の帳面を開くのと同じとき）

        // 消耗品のこれまでの動きと、画面の操作の記録の古いものを、起動したときと、1日に1回消す
        system._operationLog = IdentityDatabase.OpenOperationLog(b => Configure(b, IdentityDatabase.Schema));
        system._historyPurger = new HistoryPurger(consumables, settings.HistoryRetention, system._operationLog, settings.OperationRetention, timeProvider, loggerFactory.CreateLogger<HistoryPurger>(), notices, system.AfterWorkAsync);
        await system._historyPurger.PurgeOperationsAsync(cancellationToken).ConfigureAwait(false);

        // 外の相手の知らせも、処理を終えたあとに後始末をする
        // 上位と連携するワークでは、装置とローダーの知らせ（入庫した、受け入れできる、加工が終わった、取り出された）を受けない（上位が受ける）
        partners.Attach(new ExternalPartnerTargets(consumables, transferDesk, workLedger, workHostLink.EquipmentSignalsTo(workLedger), workSettings, system.AfterWorkAsync));

        // 交通整理のタイマー（緊急停止が長引いたときの立て直しなど）と、配車のタイマー（受け渡しが終わらないかの確かめ）のあとも、後始末をする
        // 消耗品の管理のタイマー（プレートの応答待ち、補充の待ち）のあとも同じ
        traffic.AttachAfterBackgroundWork(system.AfterWorkAsync);
        dispatching.AttachAfterBackgroundWork(system.AfterWorkAsync);
        consumables.AttachAfterBackgroundWork(system.AfterWorkAsync);

        // 上位への報告を裏で送り終えたあとも同じ（送れなくなったことなどの知らせを届ける）
        hostReporting?.Channel.AttachAfterBackgroundWork(system.AfterWorkAsync);
        workHostLink.AttachAfterBackgroundWork(system.AfterWorkAsync);

        // 仮の上位を使うなら、上位の代わりに頼みを出す入り口を、上位との連携の窓口につなぐ（頼みのあとも、後始末をする）
        (workHostLink as WorkHostLinkPart.Linked)?.AttachSimulatedHost(system.AfterWorkAsync);
        (workHostLink as WorkHostLinkPart.CellLinked)?.AttachSimulatedHost(system.AfterWorkAsync);
        (consumableHostLink as ConsumableHostLinkPart.Linked)?.AttachSimulatedHost(system.AfterWorkAsync);

        // 交通整理と配車と消耗品の管理のタイマーの処理が失敗したら、ログと画面で知らせる（イベントを受けた処理の失敗と同じ扱い。やり直さない）
        Task ReportTimerFailureAsync(string work, Exception exception) => AfterWorkFailures.ReportTimerFailureAsync(work, exception, notices, logger);
        traffic.AttachTimerFailures(ReportTimerFailureAsync);
        dispatching.AttachTimerFailures(ReportTimerFailureAsync);
        // 配車が搬送を受け付けたあとの割り当ての失敗も、ログと画面で知らせる（頼んだ側へは、受け付けたことを成功として返す）
        dispatching.AttachAssignmentFailures((work, exception) => AfterWorkFailures.ReportAssignmentFailureAsync(work, exception, notices, logger));
        consumables.AttachTimerFailures(ReportTimerFailureAsync);
        workHostLink.AttachTimerFailures(ReportTimerFailureAsync); // 先回りを見直すタイマー（コネクテッド）

        // 起動したときは、いつも停止から始める（設定があれば、すぐスタートにする）
        await dispatching.StopAsync(cancellationToken).ConfigureAwait(false);
        // 画面の操作を通らない停止も、上位へ全体の状態として報告する（上位へ報告するのは、AGV の警報と同じく1つの窓口だけ）
        await workHostLink.NoticeStoppedOnLaunchAsync(cancellationToken).ConfigureAwait(false);
        await consumableHostLink.NoticeStoppedOnLaunchAsync(cancellationToken).ConfigureAwait(false);

        // 外の相手が、起動したときの知らせを出す（仮の相手の組では、ワークを扱う装置とローダーの「受け入れできる」）
        await partners.StartAsync(cancellationToken).ConfigureAwait(false);
        // 読み直した版が、今の検証の決まりに合わなければ知らせる（合わないあいだ、配車は運転をスタートさせない）
        await OutdatedMapWarning.WarnAsync(map.CurrentVersion, map.CurrentProblems, notices, logger, cancellationToken).ConfigureAwait(false);
        if (settings.StartOnLaunch)
        {
            await LaunchStart.StartAsync(dispatching, notices, logger, cancellationToken).ConfigureAwait(false);
        }

        await system.AfterWorkAsync(cancellationToken).ConfigureAwait(false);
        return system;
    }

    /// <summary>
    /// 画面とつなぐ SignalR のサービスを登録する（<c>app.Build()</c> の前に呼ぶ）。
    /// </summary>
    public static void AddScreenServices(IServiceCollection services, DatabaseOptions database)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSignalR();
        HealthEndpoints.AddServices(services, database);
        SetupEndpoints.AddServices(services);
        UserLoginEndpoints.AddServices(services, database);
        services.AddSingleton<ScreenConnections>();
        services.AddSingleton<IScreenBroadcast, HubScreenBroadcast>();
        services.AddSingleton(provider => new ScreenSender(
            provider.GetRequiredService<IHubContext<ScreenHub>>(), TimeProvider.System, provider.GetRequiredService<ILogger<ScreenSender>>()));
        services.AddSingleton(provider => new ScreenFeed(
            provider.GetRequiredService<IScreenBroadcast>(),
            TimeProvider.System,
            provider.GetRequiredService<ILogger<ScreenFeed>>()));
    }

    /// <summary>
    /// 画面へ送る AGV の様子を読む。交通整理の様子と、配車の割り当て済みの搬送を合わせる（それぞれの lock で別々に読む）。
    /// </summary>
    private IReadOnlyList<AgvSnapshot> ReadAgvs()
    {
        var assignments = Dispatching.ListAssignments().ToDictionary(a => a.Agv);
        // 運んでいるワークは、変わらない内部の番号で覚えているので、今の ID に引き直して出す（記録になければ出さない）
        var workTrips = TransportWorkView.WorkIdsOnTrips(WorkTrips(), WorkLedger.Works());
        return [.. Traffic.ListAgvs().Select(view => AgvSnapshot.From(view, assignments.GetValueOrDefault(view.Id), TransferEndpointNames.DisplayName, t => workTrips.GetValueOrDefault(t)))];
    }

    /// <summary>ワークの搬送と、運んでいるワーク：このシステムが頼んだもの（搬送計画）と、上位の頼みで運んでいるもの（どちらか一方だけが、組み込まれている）。</summary>
    private Dictionary<TransportId, WorkNumber> WorkTrips() =>
        WorkPlanning.ActiveTrips().Concat(WorkHostLink.ActiveTrips()).ToDictionary(t => t.Key, t => t.Value);

    /// <summary>
    /// 画面へ送る搬送の一覧を読む。配車の搬送に、頼んだ側（搬送計画）から聞いた中身を、搬送の番号で結び付ける（それぞれ別々に読む）。
    /// 中身を先に読むので、読むあいだに頼まれた搬送は、中身がわからないまま送ることがある（そのあとの後始末で読み直す）。
    /// </summary>
    internal IReadOnlyList<TransportSnapshot> ReadTransports()
    {
        var workContents = WorkHostLink.WorkContents;
        var descriptions = ToolPlanning.DescribeTransports();
        var refused = Consumables.RefusedTransfers().ToDictionary(r => r.Transport);
        var running = Dispatching.IsRunning;
        var agvs = Traffic.ListAgvs().ToDictionary(a => a.Id.Value);
        var works = WorkLedger.Works().ToDictionary(w => w.Number);
        var removedWorks = WorkLedger.RemovedWorks();
        var containers = ConsumableHostLink.Containers().ToDictionary(c => c.Id);
        return [.. Dispatching.ListTransports().Select(t =>
            TransportSnapshot.From(t, descriptions.GetValueOrDefault(t.Transport), TransferEndpointNames.DisplayName, NotReadyOf, refused.GetValueOrDefault(t.Transport), running, WorkOf(t), ContainerOf(t)))];

        // 消耗品の入れ物の搬送（消耗品のスタンダード）なら、運んでいる入れ物（ID と種類。中身は知らない）
        TransportContainerView? ContainerOf(TransportListing listing) =>
            listing.Requester == HostLinkTransports.ConsumableRequester && listing.CargoRefs is [var cargo] ? TransportContainerView.OfCargo(cargo, containers) : null;

        // ワークの搬送なら、運んでいるワーク（運ぶものの参照は、ワークの変わらない内部の番号。今の ID に引き直して出す。記録から外したワークは、外したときの ID で）。
        // ワークの中身を上位が持つとき（上位と連携している）は、ID だけを出す
        TransportWorkView? WorkOf(TransportListing listing)
        {
            if (listing.Requester is not (WorkTransports.Requester or HostLinkTransports.WorkRequester) || listing.CargoRefs is not [var cargo])
            {
                return null;
            }

            var work = TransportWorkView.OfCargo(cargo, works, removedWorks);
            return workContents switch
            {
                WorkContentsHolder.System => work,
                WorkContentsHolder.Host => work.WithoutContents(),
                _ => throw new InvalidOperationException($"知らない、ワークの中身を持つ相手です（{workContents}）。"),
            };
        }

        // 中断した搬送のやり直し・取りやめを選べない理由（配車の DispatchingService.RetryInterruptedAsync と同じ決まり）
        string? NotReadyOf(string agv) =>
            !agvs.TryGetValue(agv, out var view) || view.State != AgvState.Idle ? "positionReset"
            : view.Control != ControlStatus.Auto ? "notAuto"
            : null;
    }

    /// <summary>
    /// 画面へ送る、ワークの一覧のもとを読む。ワークの中身をだれが持つか（上位と連携しているなら、上位）を添える：上位が持つなら、画面へ送る形にするときに、
    /// 中身（段階、レシピ、サイズ、優先度、工程の数、装置の上の加工の段階、レシピとサイズの一覧、入庫の指定をするもと）を落とす。
    /// </summary>
    internal WorksScreenState ReadWorks() =>
        new(WorkLedger.Works(), [.. WorkSettings.Recipes().Select(r => r.Id)], WorkSettings.Sizes())
        {
            Loaders = [.. WorkSettings.Loaders().Where(l => l.Setting is LoaderConfigured).Select(l => l.Registration.SerialNumber)],
            Devices = [.. WorkSettings.DeviceSettings().Select(d => d.Device)],
            DesignationSource = WorkSettings.DesignationSource(),
            ScreenDesignation = WorkHostLink.ScreenDesignation(WorkSettings.DesignationSource()),
            WorkContents = WorkHostLink.WorkContents,
        };

    /// <summary>
    /// 画面へ送る、構成（消耗品の構成と、ワークの設定）のもとを読む。ワークの中身を上位が持つなら、画面へ送る形にするときに、レシピの一覧と、
    /// 入庫の指定をするもとを落とす。
    /// </summary>
    internal ScreenConfiguration ReadScreenConfiguration() => SettingsRevisions.ReadConsistent(() =>
        new ScreenConfiguration(Consumables.ReadConfiguration(), WorkSettings.Sizes(), WorkSettings.FrameTypes())
        {
            DeviceWorkSettings = WorkSettings.DeviceSettings(),
            Loaders = WorkSettings.Loaders(),
            Recipes = WorkSettings.Recipes(),
            FramedCarrier = WorkSettings.CarrierFor(WorkForm.Framed),
            BareCarrier = WorkSettings.CarrierFor(WorkForm.Bare),
            DesignationSource = WorkSettings.DesignationSource(),
            WorkContents = WorkHostLink.WorkContents,
            UpstreamDesignation = WorkHostLink.UpstreamDesignation,
            Revisions = SettingsRevisions.Of(SettingsRevisions.ConfigurationTabs),
        });

    /// <summary>
    /// 画面へ送る、すべての消耗品の記録を読む。予約の付いた消耗品には、入っている搬送の番号と、AGV を割り当て済みかを結び付ける（それぞれ別々に読む）。
    /// </summary>
    private IReadOnlyList<ConsumableSnapshot> ReadConsumables()
    {
        var transports = new ConsumableTransports(Dispatching.ListTransports(), ToolPlanning.DescribeTransports(), TransferEndpointNames.DisplayName);
        return [.. Consumables.ReadConsumables().Select(record => ConsumableSnapshot.From(record, transports))];
    }

    /// <summary>
    /// 画面へ送る、AGV と AGV の種類の登録を読む。登録（メモリに写したもの）に、動いている AGV のコントロールステータスと、選べるキャリアの種類を合わせる。
    /// </summary>
    private FleetScreenState ReadFleet() => SettingsRevisions.ReadConsistent(ReadFleetNow);

    private FleetScreenState ReadFleetNow()
    {
        var fleet = Fleet.Current;
        var controls = Traffic.ListAgvs().ToDictionary(a => a.Id.Value, a => AgvSnapshot.ControlText(a.Control));
        var agvs = fleet.Agvs.Select(a => new FleetAgvView(a.SerialNumber, a.Type, a.Carrier, controls.GetValueOrDefault(a.SerialNumber), a.Registration)).ToArray();
        return new FleetScreenState(fleet, agvs, [.. CarrierTypes(Consumables, WorkSettings).Select(c => c.Value)]) { Revisions = SettingsRevisions.Of(SettingsRevisions.FleetTabs) };
    }

    /// <summary>
    /// AGV に付けるキャリアの種類の候補：消耗品の管理のキャリアの種類（専用 AGV 搬送とプレート）と、ワークの形ごとのキャリアの種類（重ねず、名前の順）。
    /// </summary>
    internal static IReadOnlyList<CarrierTypeId> CarrierTypes(IConsumablesLayout consumables, IWorkSettings works) =>
        [.. consumables.CarrierTypes
            .Concat(new[] { WorkForm.Framed, WorkForm.Bare }.Select(works.CarrierFor).OfType<WorkCarrierSet>().Select(c => c.Carrier))
            .Distinct()
            .OrderBy(c => c.Value, StringComparer.Ordinal)];

    /// <summary>
    /// 画面へ送るマップの様子を読む。公開中の版と、消耗品の管理の装置とステーションを、受け渡しパネルで結び付ける（それぞれ別々に読む）。
    /// 外形のない受け渡しパネルの装置とステーションは、マップに描けないので入れない。
    /// </summary>
    private ScreenMapState ReadMap()
    {
        if (_map.Current is not PublishedMap { Snapshot: { Drawing: Drawn { Drawing: var drawing } } map })
        {
            return ScreenMapState.Empty;
        }

        var placements = drawing.Placements;

        var endpoints = Consumables.Devices.Select(d => (Id: d.Value, Kind: "device", Consumables.DeviceEndpoint(d).Panel))
            .Concat(Consumables.Stations.Select(s => (Id: s.Value, Kind: "station", Consumables.StationEndpoint(s).Panel)));
        var equipment = endpoints
            .Where(e => placements.TryGetValue(e.Panel, out var placement) && placement.Outline is Outline)
            .Select(e => new EquipmentView(e.Id, e.Kind, e.Panel.Value, OutlineView.From((Outline)placements[e.Panel].Outline)))
            .OrderBy(e => e.SerialNumber, StringComparer.Ordinal)
            .ToArray();
        return new ScreenMapState(_map.CurrentVersion, map, equipment);
    }

    /// <summary>
    /// 画面の頭に出す、上位システムとの連携の様子を読む：今のモード（ワークと消耗品それぞれ）と、上位との通信が切れているか
    /// （上位との連携を組み込んでいなければ「連携していない」）。
    /// </summary>
    internal HostLinkScreenState ReadHostLink() => new(_hostLinkProfile.Modes, WorkHostLink.Connection != HostConnectionState.NotLinked ? WorkHostLink.Connection : ConsumableHostLink.Connection)
    {
        WorkHostLinked = WorkHostLink.WorkHostLinked,
        Hold = WorkHostLink.OperationHold(Dispatching.IsRunning),
    };

    /// <summary>画面へ送る、消耗品の入れ物の一覧（消耗品のスタンダード。ID の順）。組み込んでいなければ、ない。</summary>
    internal IReadOnlyList<ContainerSnapshot> ReadContainers() => [.. ConsumableHostLink.Containers().Select(ContainerSnapshot.From)];

    /// <summary>公開中のマップの受け渡しパネル（特殊消耗品受け渡しパネルを含む）。まだ公開していなければ空。</summary>
    private IReadOnlySet<PanelId> TransferPanels() =>
        _map.Current is PublishedMap { Snapshot: var map } ? map.Panels.Where(p => p.Type is PanelType.Transfer or PanelType.SpecialTransfer).Select(p => p.Id).ToHashSet() : [];

    /// <summary>
    /// 装置・ステーション・上位システムのシミュレーターが、通知する時刻が来た頼みを通知し終えるまで待つ。
    /// 時刻を手で進めるとき（早送りのシミュレーション）に、進めたあとで呼ぶ。
    /// </summary>
    public async Task WhenSimulatorIdleAsync()
    {
        await (_partners?.WhenIdleAsync() ?? Task.CompletedTask).ConfigureAwait(false);
    }

    /// <summary>
    /// 照合の確かめのため、仮のステーションか装置に、この入れ物の受け渡しの完了を、ほかの ID で知らせさせる（取り違えた入れ物。消耗品のスタンダードの通しのテスト）。
    /// </summary>
    public void ReportContainerAs(ContainerId granted, ContainerId reported) =>
        (_partners as SimulatedPartners ?? throw new InvalidOperationException("仮の相手がありません。")).ReportContainerAs(granted, reported);

    /// <summary>ワークの装置とローダーの仮の相手の、加工の時間と取り出すまでの時間を、頼まれるたびに決める関数にする（構成を比べるシミュレーション）。</summary>
    public void UseWorkEquipmentTimings(Func<DeviceSerialNumber, TimeSpan> processingTime, Func<LoaderSerialNumber, TimeSpan> takeOutTime) =>
        (_partners as SimulatedPartners ?? throw new InvalidOperationException("ワークの装置とローダーの仮の相手がありません。")).UseWorkEquipmentTimings(processingTime, takeOutTime);

    /// <summary>
    /// 処理のあとの後始末。たまったイベントを届けてから、画面へ様子を送る（変わっていれば）。
    /// HTTP のリクエスト、シミュレーターの通知、交通整理と配車のタイマーのあとは、すべてここを通す。
    /// 失敗したら、ログに残して画面で知らせ、例外は外へ出さない（画面の操作は結果を先に返しているため。基本の原則5）。
    /// </summary>
    public Task AfterWorkAsync(CancellationToken cancellationToken) =>
        AfterWorkFailures.RunAsync(DeliverAndPublishAsync, Notices, _logger, cancellationToken);

    private async Task DeliverAndPublishAsync(CancellationToken cancellationToken)
    {
        await Delivery.FlushAsync(cancellationToken).ConfigureAwait(false);
        if (_screen is { } screen)
        {
            await screen.PublishIfChangedAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>画面からの操作（状態を変える頼み）か。ログインと、画面とのつながり（ハブ）は除く。</summary>
    internal static bool IsScreenOperation(HttpRequest request) =>
        !HttpMethods.IsGet(request.Method)
        && !HttpMethods.IsHead(request.Method)
        && !request.Path.StartsWithSegments("/identity", StringComparison.Ordinal)
        && !request.Path.StartsWithSegments("/hubs", StringComparison.Ordinal);

    /// <summary>
    /// HTTP の窓口と、画面とつなぐハブ（<c>/hubs/screen</c>）を開く。リクエストを処理し終えたら、後始末をする。
    /// </summary>
    /// <remarks>先に <see cref="AddScreenServices"/> でサービスを登録しておく。</remarks>
    public void MapEndpoints(WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var screen = app.Services.GetRequiredService<ScreenFeed>();
        screen.Attach(new ScreenSources(() => Dispatching.IsRunning, ReadAgvs, () => Notices.Recent, ReadMap, Consumables.ReadStatuses, ReadTransports, ReadConsumables, ReadFleet, ReadScreenConfiguration, ReadWorks)
        {
            HostLink = ReadHostLink,
            WorkWatch = WorkHostLink.Watch,
            Containers = ReadContainers,
            EquipmentState = () => SettingsRevisions.ReadConsistent(() => new EquipmentScreenState(Consumables.ReadStatuses(), SettingsRevisions.Of([SettingsRevisions.StockerTab]))),
        });
        _screen = screen;

        var operationLog = _operationLog ?? throw new InvalidOperationException("操作の記録が組み立てられていません。");
        var recorder = new OperationRecorder(operationLog, Notices, _timeProvider, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger<OperationRecorder>());
        app.Use(async (context, next) =>
        {
            // 画面の操作は、だれが何をしたかを残してから、答えを返し終える（docs/domain/system.md「操作の記録」）
            await recorder.RunAsync(context, next).ConfigureAwait(false);

            // 死活監視の口は、何も変えないので後始末をしない（後始末が詰まっていても、生きているかに答えられるように）
            if (HealthEndpoints.IsHealthCheck(context.Request))
            {
                return;
            }

            // 画面の操作の結果は、続きの処理（イベントを届けた先の判断、画面へ送る様子）を待たずに返す（docs/domain/system.md「応答時間」）。
            // 続きの処理の結果は、画面の更新で届く。ログインと画面とのつながり（ハブ）は、これまでどおり後始末のあとに返す
            if (IsScreenOperation(context.Request))
            {
                await context.Response.CompleteAsync().ConfigureAwait(false);
            }

            // リクエストが途中で切れても、受け付けた処理のイベントは届け、画面へ様子を送る
            await AfterWorkAsync(CancellationToken.None).ConfigureAwait(false);
        });
        app.MapHub<ScreenHub>("/hubs/screen", options =>
        {
            options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
            options.LongPolling.PollTimeout = TimeSpan.FromSeconds(15);
        }).RequireAuthorization(UserLoginEndpoints.Ready);
        HealthEndpoints.Map(app, OpenedSchemas);
        OperationLogEndpoints.Map(app, operationLog);
        SetupEndpoints.Map(app, _firstAdministrator, _timeProvider);
        UserLoginEndpoints.Map(app, _timeProvider, Notices, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FlowHub.Api.UserLogins"));
        var gatewayAlerts = new GatewayAlerts(app.Services.GetRequiredService<ILoggerFactory>().CreateLogger<GatewayAlerts>(), Notices, _timeProvider);
        app.MapAgvEndpoints(new AgvLink(Traffic), _agvEndpoints, _timeProvider, gatewayAlerts);
        // 上位からの窓口（搬送の頼み、取りやめ、外へ出た知らせ、問い合わせ）。設定したキーで守る。ワークの搬送が上位と連携していなければ、「連携していない」と断る
        // インテグレーテッドで上位とつないでいれば、セルとしての窓口（/host/cell/…）を開く。選んでいないほうの窓口は、「連携していない」と断る
        // 消耗品のスタンダードなら、入れ物の搬送の頼みの窓口（/host/consumables/…）も開く
        app.MapHostEndpoints(WorkHostLink.Window, WorkHostLink.CellWindow, ConsumableHostLink.Window, _hostKey, gatewayAlerts);
        app.MapSystemEndpoints(Dispatching, NoticeOperationStoppedAsync, ReadHostLink);
        app.MapMessageEndpoints(SeenMarks);
        app.MapTransportEndpoints(Dispatching, Consumables, WorkHostLink.CancelHeldAsync);
        app.MapAgvOperationEndpoints(Traffic, Dispatching, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FlowHub.Api.AgvOperations"));
        app.MapAgvRegistrationEndpoints(Fleet, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FlowHub.Api.AgvRegistrations"), SettingsRevisions);
        app.MapFleetEndpoints(Fleet, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FlowHub.Api.FleetOperations"), SettingsRevisions);
        // 消耗品の画面の操作の出し分け：インテグレーテッドは、搬送計画を通る窓口（ストッカーの設定、出庫、指名、手入力など）。
        // スタンダードは、入れ物の現場の操作（所在を直す、取り除いた）の窓口（上位の役割の操作は、上位が持つので開かない）
        ToolPlanning.MapEndpoints(app, Consumables, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FlowHub.Api.ConsumableOperations"), SettingsRevisions);
        ConsumableHostLink.MapEndpoints(app, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FlowHub.Api.ContainerOperations"));
        app.MapMapDraftEndpoints(_map, MapPublisher, _timeProvider, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FlowHub.Api.MapDrafts"));
        app.MapConfigurationEndpoints(
            Consumables, TransferPanels, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FlowHub.Api.ConfigurationOperations"), SettingsRevisions, consumableHostRoleOnScreen: !_hostLinkProfile.ConsumableLinked);
        app.MapWorkEndpoints(WorkLedger, WorkLedger, WorkTransfers ?? throw new InvalidOperationException("ワークの受け渡しが組み立てられていません。"), app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FlowHub.Api.WorkOperations"), WorkHostLink.HostRoleOnScreen,
            (work, recipe, size, priority, token) => WorkHostLink.DesignateOnScreenAsync(WorkLedger, WorkSettings.DesignationSource(), work, recipe, size, priority, token));
        app.MapWorkSettingsEndpoints(WorkSettings, TransferPanels, app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("FlowHub.Api.ConfigurationOperations"), SettingsRevisions, WorkHostLink.HostRoleOnScreen, WorkHostLink.UpstreamDesignation);
    }

    private FlowHubMetrics? _metrics;

    /// <summary>メトリクス（P2。メーター FlowHub）。起動の口が作ってから渡す。</summary>
    internal FlowHubMetrics Metrics => _metrics ?? throw new InvalidOperationException("メトリクスを作る前です。");

    public void Dispose()
    {
        _partners?.Dispose(); // 外の相手の知らせ（入庫）を先に止める
        SettingsRevisions.Dispose();
        _historyPurger?.Dispose();
        Fleet.Dispose();
        MapPublisher.Dispose();
        ToolPlanning.Dispose();
        WorkPlanning.Dispose();
        WorkHostLink.Dispose();
        ConsumableHostLink.Dispose();
        _hostReporting?.Dispose(); // 窓口を閉じたあとで、報告を送るのを止める
        WorkTransfers?.Dispose();
        _transferDesk?.Dispose();
        Consumables.Dispose();
        Dispatching.Dispose();
        Traffic.Dispose();
        _metrics?.Dispose();
    }

    /// <summary>
    /// 交通整理と配車の両方に登録されている AGV だけを登録する。片方にしかない AGV は、ログで警告し、画面で知らせる。
    /// </summary>
    private static async Task RegisterAgvsAsync(
        TrafficService traffic,
        ITrafficStore trafficStore,
        DispatchingService dispatching,
        IDispatchingRegistry dispatchingStore,
        INoticeBoard notices,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var inTraffic = await trafficStore.LoadAgvsAsync(cancellationToken).ConfigureAwait(false);
        var inDispatching = (await dispatchingStore.LoadAgvsAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(a => a.Id);

        foreach (var agv in inTraffic)
        {
            if (!inDispatching.Remove(agv.Id, out var dispatchingAgv))
            {
                LogMissingIn(logger, agv.Id.ToString(), "配車");
                await PostMismatchAsync(notices, agv.Id.ToString(), "走行", cancellationToken).ConfigureAwait(false);
                continue;
            }

            traffic.RegisterAgv(agv.Id, agv.Motion, agv.CanTravelSpecialTransfer);
            dispatching.RegisterAgv(agv.Id, dispatchingAgv.Carrier, dispatchingAgv.GoChargeBelowPercent, dispatchingAgv.ResumeAtPercent);
        }

        foreach (var id in inDispatching.Keys.OrderBy(id => id.Value, StringComparer.Ordinal))
        {
            LogMissingIn(logger, id.ToString(), "交通整理");
            await PostMismatchAsync(notices, id.ToString(), "配車", cancellationToken).ConfigureAwait(false);
        }

        // 自動で登録して、種類が決まっていない AGV は、切り離しの AGV と同じに答える
        foreach (var unconfigured in (await trafficStore.LoadAgvRegistrationsAsync(cancellationToken).ConfigureAwait(false)).Where(r => r.Type is AgvTypeUndecided))
        {
            traffic.MarkUnconfigured(unconfigured.Id);
        }
    }

    /// <summary>登録の食い違いを画面で知らせる。</summary>
    /// <param name="registeredIn">登録されている側（画面の言葉で「走行」か「配車」）。</param>
    private static Task<Notice> PostMismatchAsync(INoticeBoard notices, string agv, string registeredIn, CancellationToken cancellationToken) =>
        notices.PostAsync(
            "AGV の登録が食い違っています",
            $"{agv} は{registeredIn}の側にだけ登録されているので、動かしていません。AGV と AGV の種類の登録の画面で、登録をそろえてください。",
            NoticeAudience.WithPermission(PermissionName.ViewAgvs), cancellationToken);

    /// <summary>運転状態を、画面で停止にした（配車は知らせてこないので、上位とつなぐ窓口へ伝える。上位へ報告するのは、AGV の警報と同じく1つの窓口だけ）。</summary>
    private async Task NoticeOperationStoppedAsync(bool wasRunning, CancellationToken cancellationToken)
    {
        await WorkHostLink.NoticeOperationStoppedAsync(wasRunning, cancellationToken).ConfigureAwait(false);
        await ConsumableHostLink.NoticeOperationStoppedAsync(wasRunning, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>再起動したときに、記録で AGV の中にあったので所在不明にした入れ物（消耗品のスタンダード）を、ログと画面で知らせる（基本の原則5）。</summary>
    private static async Task WarnContainersLostOnRestartAsync(IReadOnlyList<ContainerRecord> lost, INoticeBoard notices, ILogger logger, CancellationToken cancellationToken)
    {
        if (lost.Count == 0)
        {
            return;
        }

        var ids = string.Join("、", lost.Select(c => c.Id.Value));
        LogContainersLostOnRestart(logger, ids);
        await notices.PostAsync(
            "再起動したので、AGV の中にあった入れ物を所在不明にしました",
            $"{ids} は、再起動する前は AGV の中にありましたが、積んだ搬送が残らないので、どこにあるかわかりません。現物を確かめて、消耗品の検索と手入力の画面の入れ物の一覧で、所在を直してください。",
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "再起動したので、AGV の中にあった入れ物 {Ids} を所在不明にしました（積んだ搬送が残らないため）。")]
    private static partial void LogContainersLostOnRestart(ILogger logger, string ids);

    /// <summary>再起動したときに、記録で AGV の中にあったので所在不明にした消耗品を、ログと画面で知らせる（基本の原則5）。</summary>
    private static async Task WarnLostOnRestartAsync(IReadOnlyList<ConsumableId> lost, INoticeBoard notices, ILogger logger, CancellationToken cancellationToken)
    {
        if (lost.Count == 0)
        {
            return;
        }

        var ids = string.Join("、", lost.Select(id => id.Value));
        LogLostOnRestart(logger, ids);
        await notices.PostAsync(
            "再起動したので、AGV の中にあった消耗品を所在不明にしました",
            $"{ids} は、再起動する前は AGV の中にありましたが、積んだ搬送が残らないので、どこにあるかわかりません。現物を確かめて、消耗品の検索と手入力で直してください。",
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "再起動したので、AGV の中にあった消耗品 {Ids} を所在不明にしました（積んだ搬送が残らないため）。")]
    private static partial void LogLostOnRestart(ILogger logger, string ids);

    /// <summary>
    /// 再起動したときに、AGV が積んでいたので頼みを終えたプレートを、ログと画面で知らせる（docs/domain/system.md「外部とのやり取りと、再起動の決まり」。D9。基本の原則5）。
    /// </summary>
    private static async Task WarnPlatesLostOnRestartAsync(IReadOnlyList<PlateRequestRecord> lost, INoticeBoard notices, ILogger logger, CancellationToken cancellationToken)
    {
        foreach (var plate in lost)
        {
            var where = $"{plate.Device} の置き場所{plate.Place}";
            LogPlateLostOnRestart(logger, plate.Id.ToString(), where);
            await notices.PostAsync(
                "再起動したので、AGV が積んでいたプレートを所在不明にしました",
                $"{where} へ届ける途中だったプレート {plate.Id} は、再起動する前は AGV の中にありましたが、積んだ搬送が残らないので、どこにあるかわかりません。頼みを終えました。現物を確かめてください。",
                NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "再起動したので、AGV が積んでいたプレート {Plate}（{Where} へ届ける途中）を所在不明にし、頼みを終えました（積んだ搬送が残らないため）。")]
    private static partial void LogPlateLostOnRestart(ILogger logger, string plate, string where);

    /// <summary>待つ時間の設定が誤っていたら、既定の時間で動くことを、ログと画面で知らせる。</summary>
    private static async Task WarnRejectedSettingAsync(TimeoutSetting setting, INoticeBoard notices, ILogger logger, CancellationToken cancellationToken)
    {
        if (setting is not TimeoutSetting.Rejected { Written: var written })
        {
            return;
        }

        var effect = setting.EffectText();
        LogRejectedTimeout(logger, setting.Key, written, effect);
        await notices.PostAsync(
            "設定の誤り",
            $"{setting.Key} の「{written}」は使えないので、{effect}。0 より長い時間を \"00:00:10\" の形で書いてください。",
            NoticeAudience.Administrators, cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Key} の「{Written}」は使えないので、既定の時間で動きます（{Effect}）。0 より長い時間を \"00:00:10\" の形で書いてください。")]
    private static partial void LogRejectedTimeout(ILogger logger, string key, string written, string effect);

    /// <summary>書いてあっても読まないキーを、ログと画面（管理者へ）で知らせる（起動は止めない。docs/domain/system.md「設定の誤りの基準」）。</summary>
    private static async Task WarnUnusedKeysAsync(IReadOnlyList<string> keys, INoticeBoard notices, ILogger logger, CancellationToken cancellationToken)
    {
        foreach (var key in keys)
        {
            LogUnusedKey(logger, key);
            await notices.PostAsync(
                "設定の誤り",
                $"{key} は使わないキーなので、読みません。AGV との通信が切れたとみなす時間は {TimeoutSetting.AgvContactLossKey} に書いてください（今は {TimeoutSetting.AgvContactLossKey} の値で動いています）。",
                NoticeAudience.Administrators, cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Key} は使わないキーなので、読みません（AGV との通信が切れたとみなす時間は Traffic:ContactLossAfter に書く）。")]
    private static partial void LogUnusedKey(ILogger logger, string key);

    /// <summary>モードを変えて再起動して、前のモードの知らせの覚えを捨てたときの、画面のメッセージの題。</summary>
    internal const string WorkModeChangedTitle = "ワークの搬送のモードが変わったので、前のモードの知らせの覚えを捨てました";

    /// <summary>前の起動のモードがわからないまま、残っていた知らせの覚えを捨てたときの、画面のメッセージの題。</summary>
    internal const string WorkModeUnrecordedTitle = "前の起動のワークの搬送のモードがわからないので、残っていた知らせの覚えを捨てました";

    /// <summary>
    /// モードを変えて再起動して前のモードの知らせの覚えを捨てたら、ログと画面で1回知らせる（docs/domain/host-link.md「モードを変えたとき」。基本の原則5）。
    /// 前の起動のモードがわからない（初めての起動か、印を残す前の DB）ときは、捨てたものがあるときだけ知らせる。
    /// </summary>
    private static async Task WarnWorkModeChangedAsync(WorkModeChange change, WorkModeMark current, INoticeBoard notices, ILogger logger, CancellationToken cancellationToken)
    {
        const string Kept = "ワークの記録（所在、レシピ、終わった工程の数など）は残しています。装置とローダーの知らせは「まだ受けていない」から始めます。";
        switch (change)
        {
            case WorkModeChange.Same:
                return;
            case WorkModeChange.Changed(var previous, var signals, var designations):
                LogWorkModeChanged(logger, LabelOf(previous), LabelOf(current), signals, designations);
                await notices.PostAsync(
                    WorkModeChangedTitle,
                    $"前の起動は{LabelOf(previous)}、今の起動は{LabelOf(current)}です。前のモードで覚えていた、装置とローダーの知らせの覚え（{signals} 件）と、まだ当てていない入庫の前の指定（{designations} 件）を捨てました。{Kept}",
                    NoticeAudience.WithPermission(PermissionName.ViewWorks), cancellationToken).ConfigureAwait(false);
                return;
            case WorkModeChange.Unrecorded(var signals, var designations):
                if (signals == 0 && designations == 0)
                {
                    return;
                }

                LogWorkModeUnrecorded(logger, LabelOf(current), signals, designations);
                await notices.PostAsync(
                    WorkModeUnrecordedTitle,
                    $"今の起動は{LabelOf(current)}です。どのモードで覚えたかわからない、装置とローダーの知らせの覚え（{signals} 件）と、まだ当てていない入庫の前の指定（{designations} 件）を捨てました。{Kept}",
                    NoticeAudience.WithPermission(PermissionName.ViewWorks), cancellationToken).ConfigureAwait(false);
                return;
            default:
                throw new InvalidOperationException($"知らない、モードを比べた結果です（{change}）。");
        }
    }

    /// <summary>画面とログに出す、ワークの搬送のモードの名前。</summary>
    private static string LabelOf(WorkModeMark mark) => (mark.Work, mark.IntegratedLinked) switch
    {
        (HostLinkMode.Standard, _) => "スタンダード",
        (HostLinkMode.Connected, _) => "コネクテッド",
        (HostLinkMode.Integrated, false) => "インテグレーテッド（上位とつながない）",
        (HostLinkMode.Integrated, true) => "インテグレーテッド（上位とつなぐ）",
        _ => throw new InvalidOperationException($"知らないモードです（{mark.Work}）。"),
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "ワークの搬送のモードが {Previous} から {Current} に変わったので、前のモードの知らせの覚え {Signals} 件と、まだ当てていない入庫の前の指定 {Designations} 件を捨てました。")]
    private static partial void LogWorkModeChanged(ILogger logger, string previous, string current, int signals, int designations);

    [LoggerMessage(Level = LogLevel.Warning, Message = "前の起動のワークの搬送のモードがわからないので（今は {Current}）、残っていた知らせの覚え {Signals} 件と、まだ当てていない入庫の前の指定 {Designations} 件を捨てました。")]
    private static partial void LogWorkModeUnrecorded(ILogger logger, string current, int signals, int designations);

    /// <summary>起動のときに、上位とつながないのに入庫の指定をするもとが「上位」になっていることを知らせる、画面のメッセージの文。</summary>
    internal const string DesignationSourceWithoutHost =
        "入庫の指定をするもとが「上位システム」になっていますが、上位システムとつなぐ設定（HostLink:WorkHost）になっていません。だれも入庫の指定をできなくなるので、画面で指定できるようにして動いています。上位システムとつなぐか、消耗品の構成の「レシピ」タブで、入庫の指定をするもとを「画面」に直してください。";

    /// <summary>
    /// 上位とつながないインテグレーテッド（スタンドアロン）なのに、入庫の指定をするもとが「上位」なら、設定の誤りとして、ログと画面で知らせる
    /// （起動は止めない。画面で指定できるようにして動かす。docs/domain/host-link.md「画面からの指定と、入庫の指定をするもと」）。
    /// </summary>
    private static async Task WarnDesignationSourceWithoutHostAsync(
        HostLinkProfile profile, WorkHostLinkPart workHostLink, DesignationSource source, INoticeBoard notices, ILogger logger, CancellationToken cancellationToken)
    {
        if (!profile.WorkStandalone || workHostLink.ScreenDesignation(source) != HostScreenDesignation.StandingIn)
        {
            return;
        }

        LogDesignationSourceWithoutHost(logger);
        await notices.PostAsync("設定の誤り", DesignationSourceWithoutHost, NoticeAudience.Administrators, cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "入庫の指定をするもとが「上位システム」ですが、上位システムとつなぐ設定（HostLink:WorkHost）になっていません。だれも指定できなくなるので、画面で指定できるようにして動きます。")]
    private static partial void LogDesignationSourceWithoutHost(ILogger logger);

    private const string MissingSetupPassword = "初期設定が完了していません。Identity:SetupPassword を設定してから起動してください。";

    [LoggerMessage(Level = LogLevel.Error, Message = MissingSetupPassword)]
    private static partial void LogMissingSetupPassword(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} は {Missing} に登録されていないので、登録しませんでした。交通整理と配車の両方に登録してください。")]
    private static partial void LogMissingIn(ILogger logger, string agv, string missing);
}
