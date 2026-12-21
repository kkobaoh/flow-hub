using System.Reflection;
using FlowHub.AgvSimulator;
using FlowHub.Api.Composition;
using FlowHub.Api.Composition.Screens;
using FlowHub.Api.Database;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Infrastructure;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Infrastructure;
using FlowHub.HostLink.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;
using FlowHub.Routing.Contracts;
using FlowHub.Simulator;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Infrastructure;
using FlowHub.Works.Contracts;
using FlowHub.Works.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>
/// 上位と連携するモード（ワークのスタンダード・コネクテッド）を、AGV を実際に走らせて通すための現場。
/// 本物と同じシステム（配車・交通整理・ワークの管理・上位との連携）を、仮の時刻（<see cref="VirtualClock"/>）で組み立て、
/// AGV の動き（<see cref="SimulatedAgv"/>）を <see cref="AgvBridge"/> でつなぐ（構成を比べるシミュレーション <see cref="SimulationRun"/> と同じ仕組み）。
/// 上位は仮の上位（設定の Simulator:UseHost）、装置とローダーは仮の相手。実時間では待たず、次に何かが起きる時刻まで、仮の時刻を飛ばす。
/// </summary>
/// <remarks>
/// マップ：通路 P1 ─ P2 ─ P3 ─ P4（通常パネル。800 mm ずつ）。P1 に、ローダー LD0001（パネル L）と LD0002（パネル L2）、P2 に、待機パネル W、
/// P3 に、装置 AA0001（パネル D）、P4 に、ローダー LD0003（パネル L3）がつながる。装置の受け渡しパネルの手前のパネル（先回りで寄せる先）は P3。
/// <code>
///   L           D     L3
///   │           │     │
///   P1 ─ P2 ─ P3 ─ P4
///   │     │
///   L2    W
/// </code>
/// LD0001 は、そのままで入庫・フレームで出庫。LD0002 と LD0003 は、そのままで入庫・そのままで出庫（AGV を装置から離す、P3 を通り抜ける、のための運ぶ先）。
/// AA0001 は、そのまま → フレーム（持てる数 1）。どちらの形も、キャリア X（どの AGV も付けている）で運ぶ。
/// </remarks>
internal sealed class WorkHostLinkSite : IAsyncDisposable
{
    public static readonly AgvSerialNumber Agv1 = new("AG0001");
    public static readonly AgvSerialNumber Agv2 = new("AG0002");
    public static readonly PanelId P1 = new("P1");
    public static readonly PanelId P2 = new("P2");
    public static readonly PanelId P3 = new("P3");
    public static readonly PanelId L = new("L");
    public static readonly PanelId L2 = new("L2");
    public static readonly PanelId D = new("D");
    public static readonly PanelId P4 = new("P4");
    public static readonly PanelId L3 = new("L3");
    public static readonly PanelId W = new("W");
    public static readonly LoaderSerialNumber Ld1 = new("LD0001");
    public static readonly LoaderSerialNumber Ld2 = new("LD0002");
    public static readonly LoaderSerialNumber Ld3 = new("LD0003");
    public static readonly DeviceSerialNumber Aa1 = new("AA0001");

    /// <summary>流し始める仮の時刻（いつも同じにして、結果を再現できるようにする）。</summary>
    public static readonly DateTimeOffset Start = new(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);

    private static readonly CarrierTypeId CarrierX = new("X");

    private readonly string _directory;
    private readonly ILoggerFactory _loggers;
    private readonly WatchingLoggerFactory _watching;
    private readonly ErrorWatch _errors;
    private readonly List<AgvBridge> _bridges = [];
    private readonly AgvLink _link;
    private readonly EventDeliveryWatch _deliveries;
    private readonly HoldGate _hold;

    private WorkHostLinkSite(
        string directory, ILoggerFactory loggers, WatchingLoggerFactory watching, ErrorWatch errors, VirtualClock clock, FlowHubSystem system, EventDeliveryWatch deliveries, HoldGate hold)
    {
        _directory = directory;
        _loggers = loggers;
        _watching = watching;
        _errors = errors;
        Clock = clock;
        Server = system;
        _link = new AgvLink(system.Traffic);
        _deliveries = deliveries;
        _hold = hold;
    }

    public VirtualClock Clock { get; }

    /// <summary>システムが出したログ（判断のわけを確かめる。失敗したときに、どこで止まったかを読む）。</summary>
    public required RecordedLogs Logs { get; init; }

    public FlowHubSystem Server { get; }

    public DateTimeOffset Now => Clock.GetUtcNow();

    public WorkHostLinkPart.Linked Linked => Assert.IsType<WorkHostLinkPart.Linked>(Server.WorkHostLink);

    /// <summary>セルとしての窓口を組み込んだ形（インテグレーテッドで上位とつなぐ現場：<see cref="StartCellAsync"/>）。</summary>
    public WorkHostLinkPart.CellLinked Cell => Assert.IsType<WorkHostLinkPart.CellLinked>(Server.WorkHostLink);

    /// <summary>仮の上位（頼みを出し、届いた報告を覚える。ワークと消耗品の窓口で、1つを分け合う）。</summary>
    public HostSimulator Host => (Server.WorkHostLink, Server.ConsumableHostLink) switch
    {
        (WorkHostLinkPart.Linked linked, _) => linked.SimulatedHost,
        (WorkHostLinkPart.CellLinked cell, _) => cell.SimulatedHost,
        (_, ConsumableHostLinkPart.Linked consumables) => consumables.SimulatedHost,
        var other => throw new InvalidOperationException($"仮の上位がありません（{other}）。"),
    };

    /// <summary>消耗品のスタンダードの窓口を組み込んだ形（<see cref="StartConsumableAsync"/>）。</summary>
    public ConsumableHostLinkPart.Linked Consumables => Assert.IsType<ConsumableHostLinkPart.Linked>(Server.ConsumableHostLink);

    /// <summary>消耗品のスタンダードの現場のステーション（ローダー LD0001 の代わりに、パネル L に置く。ダイシングブレードを扱う）。</summary>
    public static readonly StationSerialNumber St1 = new("ST0001");

    /// <summary>消耗品のスタンダードの現場の、入れ物の種類（ダイシングブレードが使うプレートの種類）。</summary>
    public static readonly FlowHub.Consumables.Contracts.PlateTypeId Blade = new("BLADE");

    /// <summary>
    /// 消耗品のスタンダード（ワークはインテグレーテッド）の現場を DB に入れて起動する（運転はスタート。仮の上位を使う）。ローダーの代わりに、ステーション ST0001 をパネル L に置き、
    /// 装置 AA0001（パネル D）にプレートの置き場所を 2 つ持たせる。プレートの種類 BLADE（ダイシングブレード）、プレートを運ぶキャリアは X（どの AGV も付けている）。
    /// ワークの設定は入れない（ワークの搬送計画は、何も運ばない）。
    /// </summary>
    public static async Task<WorkHostLinkSite> StartConsumableAsync(params AgvSerialNumber[] agvs)
    {
        var directory = Directory.CreateTempSubdirectory("flowhub-hostlink-run-").FullName;
        await SeedConsumableAsync(new DatabaseOptions { Provider = DatabaseProvider.Sqlite, SqliteDirectory = directory }, agvs.Length == 0 ? [Agv1] : agvs);
        return await LaunchAsync(directory, "00:10:00", configuration => configuration["HostLink:ConsumableMode"] = "Standard");
    }

    /// <summary>消耗品のスタンダードの現場：マップは、ワークの現場と同じ。ステーションと装置と、入れ物を運ぶのに要る消耗品の構成だけを入れる。</summary>
    private static async Task SeedConsumableAsync(DatabaseOptions options, AgvSerialNumber[] agvs)
    {
        void Configure(Microsoft.EntityFrameworkCore.DbContextOptionsBuilder b, string schema) => Databases.Configure(b, options, schema);
        Task Initialize(Microsoft.EntityFrameworkCore.DbContext c, CancellationToken t) => Databases.InitializeAsync(c, options, t);

        await SeedMapAndAgvsAsync(options, agvs);
        var panels = new HashSet<PanelId> { L, D };
        var equipment = await EquipmentDatabase.OpenAsync(b => Configure(b, EquipmentDatabase.Schema), Initialize, Token);
        var consumables = await ConsumablesDatabase.OpenAsync(b => Configure(b, ConsumablesDatabase.Schema), Initialize, equipment, Token);
        await consumables.AddProcessTypeAsync(new FlowHub.Consumables.Contracts.ProcessTypeId("カット"), Token);
        await consumables.AddPlateTypeAsync(new FlowHub.Consumables.Contracts.PlateTypeSettings(Blade, 10), Token);
        await consumables.AddKindAsync(
            new FlowHub.Consumables.Contracts.ConsumableKindSettings(
                FlowHub.Consumables.Contracts.ConsumableKind.DicingBlade, new FlowHub.Consumables.Contracts.ProcessTypeId("カット"), new FlowHub.Consumables.Contracts.PlateCarriage(Blade)),
            Token);
        consumables.SavePlateCarrier(CarrierX);
        await equipment.AddAsync(new StationRegistration(St1, L), panels, Token);
        await consumables.AddStationAsync(new FlowHub.Consumables.Contracts.StationLayout(St1, L, [FlowHub.Consumables.Contracts.ConsumableKind.DicingBlade]), Token);
        await equipment.AddAsync(new DeviceRegistration(Aa1, D, new DeviceKind("AA")), panels, Token);
        await consumables.AddDeviceAsync(new FlowHub.Consumables.Contracts.DeviceLayout(Aa1, D, [], PlatePlaces: 2), Token);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    /// <summary>入れ物の今の所在。</summary>
    public FlowHub.Consumables.Contracts.ContainerLocation ContainerLocationOf(FlowHub.Consumables.Contracts.ContainerId container) =>
        Consumables.Ledger.Containers().Single(c => c.Id == container).Location;

    /// <summary>その入れ物の頼みの、進み具合の報告（届いた順）。</summary>
    public IReadOnlyList<HostContainerProgressReport> ContainerProgressOf(HostCommandId command) =>
        [.. Reports.Select(r => r.Content).OfType<HostContainerProgressReport>().Where(p => p.Command == command)];

    /// <summary>その入れ物の頼みが、まだ終わっていないか（上位の問い合わせの、今ある搬送の一覧にあるか）。</summary>
    public bool IsContainerActive(HostCommandId command) => Consumables.Link.Transports().Any(t => t.Command == command);

    /// <summary>上位の代わりに、入れ物の搬送を頼む（頼みのあとのやり取りが落ち着くまで流す。時刻は進めない）。</summary>
    public async Task<HostRequestAnswer> RequestContainerAsync(HostContainerTransportRequest request)
    {
        var answer = await Host.RequestContainerTransportAsync(request, Token);
        await SettleAsync();
        return answer;
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>レシピ R1（1番めの工程は AA0001、2番めの工程は AB0001）。インテグレーテッドで上位とつなぐ現場で使う。</summary>
    public static readonly RecipeId R1 = new("R1");

    /// <summary>サイズ（インテグレーテッドで上位とつなぐ現場で使う）。</summary>
    public static readonly WorkSizeId Size12 = new("12インチ");

    /// <summary>2番めの工程の装置（インテグレーテッドで上位とつなぐ現場では、ローダー LD0003 の代わりに、パネル L3 に置く。フレーム → フレーム）。</summary>
    public static readonly DeviceSerialNumber Ab1 = new("AB0001");

    /// <summary>
    /// インテグレーテッドで、上位とつなぐ現場を DB に入れて起動する（運転はスタート。仮の上位を使う）。ローダー LD0003 の代わりに、装置 AB0001（フレーム → フレーム）を
    /// パネル L3 に置き、レシピ R1（AA0001 → AB0001）とサイズ 12インチを登録する。入庫の指定をするもとは「上位」。
    /// 入庫は、テストが知らせる（<see cref="EnterAsync"/>。仮のローダーは、間隔ごとの入庫を出さない）。
    /// </summary>
    /// <param name="processingDelay">仮の装置の加工の時間（加工のリクエストを受けてから「加工が終わった」を知らせるまで）。</param>
    public static async Task<WorkHostLinkSite> StartCellAsync(string processingDelay = "00:01:00", params AgvSerialNumber[] agvs)
    {
        var directory = Directory.CreateTempSubdirectory("flowhub-hostlink-run-").FullName;
        await SeedAsync(new DatabaseOptions { Provider = DatabaseProvider.Sqlite, SqliteDirectory = directory }, agvs.Length == 0 ? [Agv1] : agvs, cell: true);
        return await LaunchAsync(directory, processingDelay, configuration => configuration["HostLink:WorkHost"] = "Linked");
    }

    /// <summary>ローダー LD0001 の「入庫した」を、仮のローダーと同じ口から知らせる（やり取りが落ち着くまで流す。時刻は進めない）。</summary>
    public async Task EnterAsync(WorkId work)
    {
        Assert.IsType<WorkEntered>(await Server.WorkHostLink.EquipmentSignalsTo(Server.WorkLedger).ReportEnteredAsync(Ld1, ReadWorkId.Of(work), Token));
        await SettleAsync();
    }

    /// <summary>現場を DB に入れて、そのモードで起動する（運転はスタート）。AGV は、まだ置いていない（<see cref="PlaceAgvAsync"/>）。</summary>
    /// <param name="workMode">ワークの搬送のモード（Standard か Connected）。</param>
    /// <param name="processingDelay">仮の装置の加工の時間（コネクテッドで、降ろし終えてから「加工が終わった」を知らせるまで）。</param>
    /// <param name="agvs">登録する AGV（どれも、キャリア X）。</param>
    public static async Task<WorkHostLinkSite> StartAsync(string workMode, string processingDelay = "00:10:00", params AgvSerialNumber[] agvs)
    {
        var directory = Directory.CreateTempSubdirectory("flowhub-hostlink-run-").FullName;
        await SeedAsync(new DatabaseOptions { Provider = DatabaseProvider.Sqlite, SqliteDirectory = directory }, agvs.Length == 0 ? [Agv1] : agvs, cell: false);
        return await LaunchAsync(directory, processingDelay, configuration => configuration["HostLink:WorkMode"] = workMode);
    }

    private static async Task<WorkHostLinkSite> LaunchAsync(string directory, string processingDelay, Action<ConfigurationManager> configure)
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password"; // 画面は使わないが、起動の確かめを通すため
        configuration["System:StartOnLaunch"] = "true";
        configuration["Simulator:UseHost"] = "true";
        configuration["Simulator:DeviceTransferDelay"] = "00:00:05";
        configuration["Simulator:WorkProcessingDelay"] = processingDelay;
        configuration["Simulator:WorkTakeOutDelay"] = "00:00:30";
        configure(configuration);

        var clock = new VirtualClock(Start);
        var errors = new ErrorWatch();
        var logs = new RecordedLogs();
        var loggers = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Information).AddProvider(logs));
        var watching = new WatchingLoggerFactory(loggers, errors);
        // 届け終えたかの見張りと、届けるのを止める目印の購読は、起動の口で登録する（登録は起動のときだけ。2026-12-21）
        var deliveries = new EventDeliveryWatch();
        var hold = new HoldGate();
        var system = await FlowHubSystem.StartAsync(
            FlowHubSettings.Read(configuration, directory),
            clock,
            watching,
            subscriptions =>
            {
                deliveries.Subscribe(subscriptions);
                subscriptions.Subscribe(() => new HoldingListener(hold));
            },
            Token);
        deliveries.Attach(system);
        return new WorkHostLinkSite(directory, loggers, watching, errors, clock, system, deliveries, hold) { Logs = logs };
    }

    /// <param name="cell">インテグレーテッドで上位とつなぐ現場か（LD0003 の代わりに装置 AB0001 を置き、レシピとサイズを登録して、入庫の指定をするもとを「上位」にする）。</param>
    private static async Task SeedAsync(DatabaseOptions options, AgvSerialNumber[] agvs, bool cell)
    {
        void Configure(Microsoft.EntityFrameworkCore.DbContextOptionsBuilder b, string schema) => Databases.Configure(b, options, schema);
        Task Initialize(Microsoft.EntityFrameworkCore.DbContext c, CancellationToken t) => Databases.InitializeAsync(c, options, t);

        await SeedMapAndAgvsAsync(options, agvs);
        await SeedWorksAsync(cell);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        async Task SeedWorksAsync(bool withCell)
        {
            var panels = new HashSet<PanelId> { L, L2, D, L3 };
            var equipment = await EquipmentDatabase.OpenAsync(b => Configure(b, EquipmentDatabase.Schema), Initialize, Token);
            var consumables = await ConsumablesDatabase.OpenAsync(b => Configure(b, ConsumablesDatabase.Schema), Initialize, equipment, Token);
            await equipment.AddAsync(new DeviceRegistration(Aa1, D, new DeviceKind("AA")), panels, Token);
            await consumables.AddDeviceAsync(new FlowHub.Consumables.Contracts.DeviceLayout(Aa1, D, []), Token);
            var works = await WorksDatabase.OpenAsync(b => Configure(b, WorksDatabase.Schema), Initialize, equipment, new IgnoringPublisher(), new FakeTimeProvider(), Token);
            Assert.Equal(WorkSettingChangeResult.Saved, await works.AddDeviceSettingAsync(new DeviceWorkSetting(Aa1, WorkForm.Bare, WorkForm.Framed, 1), Token));
            Assert.Equal(WorkSettingChangeResult.Saved, await works.AddLoaderAsync(new LoaderRegistration(Ld1, L), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), panels, Token));
            Assert.Equal(WorkSettingChangeResult.Saved, await works.AddLoaderAsync(new LoaderRegistration(Ld2, L2), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Bare, 2), panels, Token));
            await works.SetCarrierAsync(WorkForm.Bare, CarrierX, Token);
            await works.SetCarrierAsync(WorkForm.Framed, CarrierX, Token);
            if (withCell)
            {
                await equipment.AddAsync(new DeviceRegistration(Ab1, L3, new DeviceKind("AB")), panels, Token);
                await consumables.AddDeviceAsync(new FlowHub.Consumables.Contracts.DeviceLayout(Ab1, L3, []), Token);
                Assert.Equal(WorkSettingChangeResult.Saved, await works.AddDeviceSettingAsync(new DeviceWorkSetting(Ab1, WorkForm.Framed, WorkForm.Framed, 1), Token));
                Assert.Equal(WorkSettingChangeResult.Saved, await works.AddSizeAsync(Size12, Token));
                var recipe = new Recipe(R1, [new RecipeStep([new RecipeStepDevice(Aa1, new DeviceDataName("d-1"))]), new RecipeStep([new RecipeStepDevice(Ab1, new DeviceDataName("d-2"))])]);
                Assert.Empty((await works.AddRecipeAsync(recipe, Token)).Problems);
                Assert.Equal(WorkSettingChangeResult.Saved, await works.SetDesignationSourceAsync(DesignationSource.Upstream, Token));
            }
            else
            {
                Assert.Equal(WorkSettingChangeResult.Saved, await works.AddLoaderAsync(new LoaderRegistration(Ld3, L3), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Bare, 2), panels, Token));
            }
        }
    }

    /// <summary>マップ（下の図）と、AGV の種類と AGV（どれも、キャリア X）を DB に入れる（ワークの現場と、消耗品のスタンダードの現場で同じ）。</summary>
    private static async Task SeedMapAndAgvsAsync(DatabaseOptions options, AgvSerialNumber[] agvs)
    {
        void Configure(Microsoft.EntityFrameworkCore.DbContextOptionsBuilder b, string schema) => Databases.Configure(b, options, schema);
        Task Initialize(Microsoft.EntityFrameworkCore.DbContext c, CancellationToken t) => Databases.InitializeAsync(c, options, t);

        var map = await MapDatabase.OpenAsync(b => Configure(b, MapDatabase.Schema), Initialize, Token);
        await map.PublishAsync(MapSnapshot.Create(
            [
                new Panel(P1, PanelType.Normal, false), new Panel(P2, PanelType.Normal, false), new Panel(P3, PanelType.Normal, false), new Panel(P4, PanelType.Normal, false),
                new Panel(L, PanelType.Transfer, false), new Panel(L2, PanelType.Transfer, false), new Panel(D, PanelType.Transfer, false), new Panel(L3, PanelType.Transfer, false),
                new Panel(W, PanelType.Standby, false),
            ],
            [
                new Connection(P1, P2, 800, new Heading(90), false), new Connection(P2, P3, 800, new Heading(90), false), new Connection(P3, P4, 800, new Heading(90), false),
                new Connection(P1, L, 800, new Heading(0), false), new Connection(P1, L2, 800, new Heading(180), false), new Connection(P3, D, 800, new Heading(0), false),
                new Connection(P4, L3, 800, new Heading(0), false), new Connection(P2, W, 800, new Heading(180), false),
            ],
            drawing: new MapDrawing(1000, new Dictionary<PanelId, PanelPlacement>
            {
                [P1] = new(new GridPosition(0, 1), CrossOffset.None, PanelOutline.None),
                [P2] = new(new GridPosition(1, 1), CrossOffset.None, PanelOutline.None),
                [P3] = new(new GridPosition(2, 1), CrossOffset.None, PanelOutline.None),
                [P4] = new(new GridPosition(3, 1), CrossOffset.None, PanelOutline.None),
                [L] = new(new GridPosition(0, 0), CrossOffset.None, PanelOutline.None),
                [L2] = new(new GridPosition(0, 2), CrossOffset.None, PanelOutline.None),
                [D] = new(new GridPosition(2, 0), CrossOffset.None, PanelOutline.None),
                [L3] = new(new GridPosition(3, 0), CrossOffset.None, PanelOutline.None),
                [W] = new(new GridPosition(1, 2), CrossOffset.None, PanelOutline.None),
            })).Snapshot!, TestContext.Current.CancellationToken);

        var traffic = await TrafficDatabase.OpenAsync(b => Configure(b, TrafficDatabase.Schema), Initialize, Token);
        await traffic.AddAgvTypeAsync("small", new AgvMotion(500, 250, 90), Token);
        var dispatching = await DispatchingDatabase.OpenAsync(b => Configure(b, DispatchingDatabase.Schema), Initialize, Token);
        await dispatching.AddAgvTypeAsync("small", goChargeBelowPercent: ChargePercent.Default, resumeAtPercent: ChargePercent.Default, Token);
        foreach (var agv in agvs)
        {
            await traffic.AddAgvAsync(agv, "small", Token);
            await dispatching.AddAgvAsync(agv, "small", CarrierX, Token);
        }
    }

    /// <summary>出したログを覚えておく。</summary>
    internal sealed class RecordedLogs : ILoggerProvider
    {
        private readonly Lock _lock = new();
        private readonly List<string> _messages = [];

        /// <summary>出したログの文（出した順）。</summary>
        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (_lock)
                {
                    return [.. _messages];
                }
            }
        }

        /// <summary>その言葉をすべて含むログがあるか。</summary>
        public bool Has(params string[] parts) => Messages.Any(m => parts.All(part => m.Contains(part, StringComparison.Ordinal)));

        public ILogger CreateLogger(string categoryName) => new Recorder(this);

        public void Dispose()
        {
            // 持っているものがない
        }

        private sealed class Recorder(RecordedLogs logs) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                var message = exception is null ? formatter(state, exception) : $"{formatter(state, exception)}（{exception.GetType().Name}：{exception.Message}）";
                lock (logs._lock)
                {
                    logs._messages.Add($"{logLevel}：{message}");
                }
            }
        }
    }

    private sealed class IgnoringPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    /// <summary>
    /// 切り離しの AGV を、決めた場所に置いてオートに戻す（位置リセットのコマンドが AGV に届き、終えると充電残量も知らせる）。搬送を割り当てられる AGV になるまで流す。
    /// </summary>
    public async Task PlaceAgvAsync(AgvSerialNumber id, PanelId panel, Heading heading)
    {
        await Server.Dispatching.ChangeControlStatusAsync(id, ControlStatus.Auto, PositionReset.To(panel, heading), Token);
        _bridges.Add(new AgvBridge(id, _link, new SimulatedAgv(new AgvSimulatorOptions(), Now), Server.AfterWorkAsync));
        await RunUntilAsync(() => AgvOf(id) is { State: AgvState.Idle, Battery: BatteryReported }, TimeSpan.FromMinutes(1), $"{id} を {panel} に置けません。");
    }

    /// <summary>交通整理が持つ、AGV の今の様子。</summary>
    public AgvView AgvOf(AgvSerialNumber id) => Server.Traffic.GetAgv(id);

    /// <summary>AGV が今いるパネル（交通整理が知っている位置）。</summary>
    public PanelId PanelOf(AgvSerialNumber id) => Assert.IsType<KnownAgvPosition>(AgvOf(id).Position).Panel;

    /// <summary>AGV（の動き）が、これまでに走った距離の合計（交通整理が数えたもの）。</summary>
    public long DistanceOf(AgvSerialNumber id) => AgvOf(id).CumulativeDistanceMm;

    /// <summary>ワークの今の所在。</summary>
    public WorkLocation LocationOf(WorkId work) => Server.WorkLedger.Works().Single(w => w.Id == work).Location;

    /// <summary>画面へ送る、コネクテッドの見える化の今の様子。</summary>
    public WorkWatchSnapshot Watch => Server.WorkHostLink.Watch().ToSnapshot(1);

    /// <summary>装置 AA0001 の、見える化の今の様子。</summary>
    public WatchedDeviceWire Device => Watch.Devices.Single(d => d.SerialNumber == Aa1.Value);

    /// <summary>仮の上位に届いた報告（届いた順）。</summary>
    public IReadOnlyList<HostReport> Reports => Host.Received;

    /// <summary>その頼みの、進み具合の報告（届いた順）。</summary>
    public IReadOnlyList<HostTransportProgressReport> ProgressOf(HostCommandId command) =>
        [.. Reports.Select(r => r.Content).OfType<HostTransportProgressReport>().Where(p => p.Command == command)];

    /// <summary>その頼みが、まだ終わっていないか（上位の問い合わせの、今ある搬送の一覧にあるか）。</summary>
    public bool IsActive(HostCommandId command) => Linked.Link.Transports().Any(t => t.Command == command);

    /// <summary>上位の代わりに、搬送を頼む（頼みのあとのやり取りが落ち着くまで流す。時刻は進めない）。</summary>
    public async Task<HostRequestAnswer> RequestAsync(HostWorkTransportRequest request)
    {
        var answer = await Host.RequestTransportAsync(request, Token);
        await SettleAsync();
        return answer;
    }

    /// <summary>今の時刻のまま、やり取りが落ち着くまで回す（後始末をし、AGV にコマンドを渡し、すぐ出る通知を知らせ、裏の処理を待つ）。</summary>
    /// <remarks>
    /// 上位への報告は、裏のスレッドで送り、送ったあとの後始末（イベントを届ける）も、そのスレッドでする。届けている途中に呼んだ後始末は、何もせずに戻るので、
    /// 後始末を呼んだだけでは、裏のスレッドが届けている途中のイベントを置いて、仮の時刻だけが先へ飛ぶことがある（裏のスレッドは、DB の書き込みなどで、実時間で少し待つ）。
    /// このため、イベントを届け終えたことを見張り（<see cref="EventDeliveryWatch"/>）で確かめ、
    /// 何も起きない回（AGV とのやり取りがなく、上位への報告も送っていない）が、2回続くまで回す。
    /// </remarks>
    public async Task SettleAsync()
    {
        for (var quiet = 0; quiet < 2;)
        {
            Token.ThrowIfCancellationRequested();
            var sent = Host.Attempts;
            await WhenBackgroundIdleAsync();
            var changed = false;
            foreach (var bridge in _bridges)
            {
                changed |= await bridge.TakeCommandsAsync(Now, Token);
                changed |= await bridge.AdvanceAsync(Now, Token);
            }

            quiet = changed || Host.Attempts != sent ? 0 : quiet + 1;
        }

        Assert.Equal(new NoFailure(), _errors.First); // システムがエラーのログを出したら、そこで失敗にする
    }

    /// <summary>
    /// ほかの処理が、イベントを届けている途中で重くなった形を作る（実時間には頼らない）：目印のイベントを届けている途中で待たせ、
    /// 返した口で放すまで、そのあとに公開したイベントを届けない（そのあいだの後始末は、届けている側がいるので、何もせずに戻る）。
    /// 放したら、ためたイベントを届け終えるまで流す（時刻は進めない）。
    /// </summary>
    public async Task<Func<Task>> HoldEventDeliveryAsync()
    {
        await SettleAsync();
        var mark = new DeliveryHold(EventMetadata.CreateRoot("delivery-hold", Clock));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _hold.Arm(mark, entered, release.Task);
        await Server.Events.PublishAsync(mark, Token);
        var delivering = Server.AfterWorkAsync(Token); // 目印を届けている途中で、待ったまま戻る
        await entered.Task.WaitAsync(Token);
        return async () =>
        {
            release.SetResult();
            await delivering;
            await SettleAsync();
        };
    }

    /// <summary>
    /// 画面で停止し（落ち着くまで流す）、そのあと、ほかの処理がイベントを届けている途中で重くなっているあいだに（<see cref="HoldEventDeliveryAsync"/>）、
    /// 画面でスタートして、すぐ画面で停止する（スタートの知らせ（配車のイベント）は、停止を伝えたあとに、遅れて届く）。落ち着くまで流して終える。
    /// </summary>
    public async Task StartAndStopOnScreenWhileDeliveryHeldAsync()
    {
        await SettleAsync(); // 起動したときのスタートの知らせを、届け終える
        await StopOnScreenAsync();
        var release = await HoldEventDeliveryAsync();
        Assert.Equal(FlowHub.Dispatching.Application.OperationStartResult.Accepted, await Server.Dispatching.StartAsync(Token));
        await Server.AfterWorkAsync(Token); // 画面の操作のあとの後始末：ほかが届けている途中なので、何もせずに戻る
        await StopOnScreenAsync();
        await release(); // 遅れて、スタートの知らせが届く
    }

    /// <summary>画面の停止の口と同じ：配車を止めて、止まったら、停止する前にスタートしていたかを添えて、上位とつなぐ窓口へ伝える。</summary>
    private async Task StopOnScreenAsync()
    {
        var wasRunning = Server.Dispatching.IsRunning;
        await Server.Dispatching.StopAsync(Token);
        Assert.False(Server.Dispatching.IsRunning);
        await Server.WorkHostLink.NoticeOperationStoppedAsync(wasRunning, Token);
        await Server.ConsumableHostLink.NoticeOperationStoppedAsync(wasRunning, Token);
    }

    /// <summary>届けるのを止めておくための目印のイベント（だれにも意味がない）。</summary>
    private sealed record DeliveryHold(EventMetadata Metadata) : IIntegrationEvent;

    /// <summary>決めた目印のイベントを受けたら、放されるまで待つ。</summary>
    /// <summary>届けるのを止める目印（<see cref="HoldEventDeliveryAsync"/> が、止めるたびに新しく構える）。</summary>
    private sealed class HoldGate
    {
        private volatile Armed? _armed;

        public void Arm(DeliveryHold mark, TaskCompletionSource entered, Task release) => _armed = new Armed(mark, entered, release);

        public Armed? Current => _armed;

        public sealed record Armed(DeliveryHold Mark, TaskCompletionSource Entered, Task Release);
    }

    private sealed class HoldingListener(HoldGate gate) : IEventSubscriber<DeliveryHold>
    {
        public async Task HandleAsync(DeliveryHold integrationEvent, CancellationToken cancellationToken)
        {
            if (gate.Current is not { } armed || !ReferenceEquals(integrationEvent, armed.Mark))
            {
                return;
            }

            armed.Entered.SetResult();
            await armed.Release.WaitAsync(cancellationToken);
        }
    }

    /// <summary>裏で進む処理（仮の相手の知らせ、タイマーの処理、イベントを届けること、上位への報告）を、終えるまで待つ。</summary>
    private async Task WhenBackgroundIdleAsync()
    {
        await Server.WhenSimulatorIdleAsync();
        await Server.Traffic.WhenTimersIdleAsync();
        await Server.Dispatching.WhenTimersIdleAsync();
        switch (Server.WorkHostLink, Server.ConsumableHostLink)
        {
            case (WorkHostLinkPart.Linked linked, _):
                await linked.WhenPrepositionIdleAsync();
                await _deliveries.WhenDeliveredAsync(Token);
                await linked.WhenReportsIdleAsync();
                break;
            case (WorkHostLinkPart.CellLinked cell, _):
                await _deliveries.WhenDeliveredAsync(Token);
                await cell.WhenReportsIdleAsync();
                break;
            case (_, ConsumableHostLinkPart.Linked consumables):
                await _deliveries.WhenDeliveredAsync(Token);
                await consumables.WhenReportsIdleAsync();
                break;
            case var other:
                throw new InvalidOperationException($"上位との連携を組み込んでいません（{other}）。");
        }
    }

    /// <summary>
    /// 条件が成り立つまで、仮の時刻を進めながら流す（次に何かが起きる時刻：AGV が動作を終える、タイマーの期限、まで飛ばすのを繰り返す）。
    /// </summary>
    /// <param name="limit">進めてよい、仮の時間の上限。過ぎても成り立たなければ、失敗にする。</param>
    public async Task RunUntilAsync(Func<bool> condition, TimeSpan limit, string because)
    {
        var deadline = Now + limit;
        while (true)
        {
            await SettleAsync();
            if (condition())
            {
                return;
            }

            var next = _bridges.Select(b => b.NextDue).Append(Clock.NextDue).Where(due => due is not null).Min();
            Assert.True(next is not null && next <= deadline, $"{because}（仮の時刻で {limit} 待ちました。今は {Now:HH:mm:ss}）\n{Describe()}");
            await AdvanceToAsync(next.Value);
        }
    }

    /// <summary>仮の時間を、決めた長さだけ流す（途中で起きることは、起きた時刻で順に進める）。</summary>
    public async Task RunForAsync(TimeSpan duration)
    {
        var end = Now + duration;
        while (true)
        {
            await SettleAsync();
            if (Now >= end)
            {
                return;
            }

            var next = _bridges.Select(b => b.NextDue).Append(Clock.NextDue).Where(due => due is not null).Min() ?? end;
            await AdvanceToAsync(next < end ? next : end);
        }
    }

    /// <summary>今の様子（失敗したときに、どこで止まったかを読むため）：配車の搬送、AGV、上位に届いた報告。</summary>
    private string Describe() => string.Join(
        '\n',
        Server.Dispatching.ListTransports().Select(t => $"搬送 {t.Transport}：{t.Progress}")
            .Concat(Server.Traffic.ListAgvs().Select(a => $"{a.Id}：{a.Position}、{a.State}、予約 [{string.Join(", ", a.ReservedPanels)}]、待ち {a.Waiting}"))
            .Concat(Reports.Select(r => $"報告 {r.Sequence}（{r.At:HH:mm:ss.fff}）：{r.Content}"))
            .Concat(Logs.Messages.TakeLast(60).Select(m => $"ログ：{m}")));

    private async Task AdvanceToAsync(DateTimeOffset target)
    {
        Clock.AdvanceTo(target > Now ? target : Now);
        await Server.WhenSimulatorIdleAsync(); // 待ち時間が明けた知らせは、別のスレッドで続くので、終わるのを待つ
        foreach (var bridge in _bridges)
        {
            await bridge.AdvanceAsync(Now, Token);
        }
    }

    public async ValueTask DisposeAsync()
    {
        Server.Dispose();
        _watching.Dispose();
        _loggers.Dispose();
        for (var attempt = 1; ; attempt++)
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(_directory, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 50)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100)); // DB のファイルを手放すまで、少し待ってやり直す（組み立てのテストと同じ）
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
        }
    }
}
