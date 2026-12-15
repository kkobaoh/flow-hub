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

    private WorkHostLinkSite(string directory, ILoggerFactory loggers, WatchingLoggerFactory watching, ErrorWatch errors, VirtualClock clock, FlowHubSystem system)
    {
        _directory = directory;
        _loggers = loggers;
        _watching = watching;
        _errors = errors;
        Clock = clock;
        Server = system;
        _link = new AgvLink(system.Traffic);
        _deliveries = new EventDeliveryWatch(system);
    }

    public VirtualClock Clock { get; }

    /// <summary>システムが出したログ（判断のわけを確かめる。失敗したときに、どこで止まったかを読む）。</summary>
    public required RecordedLogs Logs { get; init; }

    public FlowHubSystem Server { get; }

    public DateTimeOffset Now => Clock.GetUtcNow();

    public WorkHostLinkPart.Linked Linked => Assert.IsType<WorkHostLinkPart.Linked>(Server.WorkHostLink);

    /// <summary>セルとしての窓口を組み込んだ形（インテグレーテッドで上位とつなぐ現場：<see cref="StartCellAsync"/>）。</summary>
    public WorkHostLinkPart.CellLinked Cell => Assert.IsType<WorkHostLinkPart.CellLinked>(Server.WorkHostLink);

    /// <summary>仮の上位（頼みを出し、届いた報告を覚える）。</summary>
    public HostSimulator Host => Server.WorkHostLink switch
    {
        WorkHostLinkPart.Linked linked => linked.SimulatedHost,
        WorkHostLinkPart.CellLinked cell => cell.SimulatedHost,
        var other => throw new InvalidOperationException($"仮の上位がありません（{other.GetType().Name}）。"),
    };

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
        var system = await FlowHubSystem.StartAsync(FlowHubSettings.Read(configuration, directory), clock, watching, Token);
        return new WorkHostLinkSite(directory, loggers, watching, errors, clock, system) { Logs = logs };
    }

    /// <param name="cell">インテグレーテッドで上位とつなぐ現場か（LD0003 の代わりに装置 AB0001 を置き、レシピとサイズを登録して、入庫の指定をするもとを「上位」にする）。</param>
    private static async Task SeedAsync(DatabaseOptions options, AgvSerialNumber[] agvs, bool cell)
    {
        void Configure(Microsoft.EntityFrameworkCore.DbContextOptionsBuilder b, string schema) => Databases.Configure(b, options, schema);
        Task Initialize(Microsoft.EntityFrameworkCore.DbContext c, CancellationToken t) => Databases.InitializeAsync(c, options, t);

        var map = await MapDatabase.OpenAsync(b => Configure(b, MapDatabase.Schema), Initialize, Token);
        map.Publish(MapSnapshot.Create(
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
            })).Snapshot!);

        var traffic = await TrafficDatabase.OpenAsync(b => Configure(b, TrafficDatabase.Schema), Initialize, Token);
        await traffic.AddAgvTypeAsync("small", new MotionProfile(500, 250, 90), Token);
        var dispatching = await DispatchingDatabase.OpenAsync(b => Configure(b, DispatchingDatabase.Schema), Initialize, Token);
        await dispatching.AddAgvTypeAsync("small", goChargeBelowPercent: ChargePercent.Default, resumeAtPercent: ChargePercent.Default, Token);
        foreach (var agv in agvs)
        {
            await traffic.AddAgvAsync(agv, "small", Token);
            await dispatching.AddAgvAsync(agv, "small", CarrierX, Token);
        }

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
        if (cell)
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

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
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

    /// <summary>裏で進む処理（仮の相手の知らせ、タイマーの処理、イベントを届けること、上位への報告）を、終えるまで待つ。</summary>
    private async Task WhenBackgroundIdleAsync()
    {
        await Server.WhenSimulatorIdleAsync();
        await Server.Traffic.WhenTimersIdleAsync();
        await Server.Dispatching.WhenTimersIdleAsync();
        switch (Server.WorkHostLink)
        {
            case WorkHostLinkPart.Linked linked:
                await linked.WhenPrepositionIdleAsync();
                await _deliveries.WhenDeliveredAsync(Token);
                await linked.WhenReportsIdleAsync();
                break;
            case WorkHostLinkPart.CellLinked cell:
                await _deliveries.WhenDeliveredAsync(Token);
                await cell.WhenReportsIdleAsync();
                break;
            case var other:
                throw new InvalidOperationException($"上位との連携を組み込んでいません（{other.GetType().Name}）。");
        }
    }

    /// <summary>
    /// イベントを届け終えたかの見張り。組み立ての後始末（<see cref="FlowHubSystem.AfterWorkAsync"/>）は、ほかのスレッドが届けている途中なら、何もせずに戻る。
    /// それでも「ためたイベントを、すべて届け終えた」と言えるまで待てるように、目印のイベントを公開して、それが届くのを待つ。
    /// </summary>
    /// <remarks>
    /// イベントは、公開した順に、一度に1つのスレッドが届ける。目印が届いたなら、目印より前に公開されたイベントは、すべて届け終えている。
    /// 届けた先が公開した次のイベントは、目印のあとに並ぶことがあるので、「前の目印から今の目印までに、ほかのイベントが1つも届かなかった」回まで、目印を出し直す
    /// （その回のあいだに公開されたイベントがなかった、つまり、残っているイベントがない）。数えるために、すべての種類のイベントを購読する。
    /// </remarks>
    private sealed class EventDeliveryWatch
    {
        /// <summary>目印が届くのを待つ、実時間の上限（届ける側が止まったときに、テストを止めないため）。</summary>
        private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

        private readonly FlowHubSystem _system;
        private long _delivered;
        private TaskCompletionSource<long>? _mark;

        public EventDeliveryWatch(FlowHubSystem system)
        {
            _system = system;
            var count = typeof(EventDeliveryWatch).GetMethod(nameof(Count), BindingFlags.Instance | BindingFlags.NonPublic)!;
            var assemblies = typeof(FlowHubSystem).Assembly.GetReferencedAssemblies()
                .Where(name => name.Name is { } assembly && assembly.StartsWith("FlowHub.", StringComparison.Ordinal))
                .Select(Assembly.Load)
                .Append(typeof(FlowHubSystem).Assembly);
            foreach (var type in assemblies.SelectMany(assembly => assembly.GetTypes()).Where(type => type is { IsAbstract: false, IsGenericTypeDefinition: false } && typeof(IIntegrationEvent).IsAssignableFrom(type)))
            {
                count.MakeGenericMethod(type).Invoke(this, null);
            }

            system.Subscribe(() => new Listener<DeliveryMark>(_ => Volatile.Read(ref _mark)?.TrySetResult(Interlocked.Read(ref _delivered))));
        }

        /// <summary>ためたイベントを、すべて届け終えるまで待つ。</summary>
        public async Task WhenDeliveredAsync(CancellationToken cancellationToken)
        {
            long? before = null;
            while (true)
            {
                var mark = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
                Volatile.Write(ref _mark, mark);
                await _system.Events.PublishAsync(new DeliveryMark(EventMetadata.Start("delivery-mark", TimeProvider.System)), cancellationToken);
                await _system.AfterWorkAsync(cancellationToken);
                var delivered = await mark.Task.WaitAsync(Limit, cancellationToken);
                if (delivered == before)
                {
                    return;
                }

                before = delivered;
            }
        }

        private void Count<TEvent>()
            where TEvent : IIntegrationEvent => _system.Subscribe(() => new Listener<TEvent>(_ => Interlocked.Increment(ref _delivered)));

        /// <summary>目印のイベント（だれにも意味がない。届いた順を知るためだけに出す）。</summary>
        private sealed record DeliveryMark(EventMetadata Metadata) : IIntegrationEvent;

        private sealed class Listener<TEvent>(Action<TEvent> handle) : IEventSubscriber<TEvent>
            where TEvent : IIntegrationEvent
        {
            public Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken)
            {
                handle(integrationEvent);
                return Task.CompletedTask;
            }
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
