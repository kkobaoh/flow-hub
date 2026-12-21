using System.Diagnostics;
using System.Text.Json;
using FlowHub.Api.Composition;
using FlowHub.Api.Composition.Screens;
using FlowHub.Api.Database;
using FlowHub.BuildingBlocks;
using FlowHub.Gateway.Agv;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Infrastructure;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;
using FlowHub.Routing.Contracts;
using FlowHub.Simulator;
using FlowHub.Traffic;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Infrastructure;

namespace FlowHub.PerformanceTests;

/// <summary>
/// 画面の応答時間（docs/domain/system.md「応答時間」：状態が変わってから画面に出るまで、画面の操作の結果が返るまで、どちらも1秒以内。plan.md PF-3）。
/// AGV・装置・ステーション100台と、ステーションの在庫1000個で動かし、イベントを届けて画面へ送る形（JSON）にするまでを測る。
/// HTTP の通信そのものは含めない（画面の操作は、窓口が呼ぶのと同じサービスを呼んで測る。窓口は、続きの処理を待たずに結果を返す）。
/// </summary>
public sealed class ScreenTimeTests(ITestOutputHelper output) : IAsyncLifetime
{
    private const int Size = 20;
    private const int Count = 100;
    private const int StockPerStation = 10;
    private static readonly TimeSpan Target = TimeSpan.FromSeconds(1);
    private static readonly VarietyId Variety = new("V-1");
    private static readonly CarrierTypeId Carrier = new("X");

    private readonly string _directory = Path.Combine(Path.GetTempPath(), "flowhub-performance", Guid.NewGuid().ToString("N"));
    private FlowHubSystem? _system;
    private WebApplication? _app;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DatabaseOptions Database => new() { Provider = DatabaseProvider.Sqlite, SqliteDirectory = _directory };

    private static PanelId Panel(int index) => new(Grid.Id(index / Size, index % Size));

    /// <summary>格子の index 枚めのパネルに、斜め（45度）に付けた受け渡しパネル（行き止まり）。</summary>
    private static PanelId Transfer(int index) => new($"T{index:D3}");

    private static DeviceSerialNumber Device(int index) => new($"DEV-{index + 1:D3}");

    private static StationSerialNumber Station(int index) => new($"ST-{index + 1:D3}");

    /// <summary>画面へ送るものを、本物と同じく JSON にする（送り先はない）。</summary>
    private sealed class SerializingBroadcast : IScreenBroadcast
    {
        private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

        public long Bytes { get; private set; }

        public Task SendAsync(string method, object payload, CancellationToken cancellationToken)
        {
            Bytes += JsonSerializer.SerializeToUtf8Bytes(payload, payload.GetType(), Options).Length;
            return Task.CompletedTask;
        }
    }

    /// <summary>描く情報：格子のパネルを1つおきのマスに置き、受け渡しパネルは右上のマスに置く。</summary>
    private static MapDrawing Drawing() =>
        new(1000, Enumerable.Range(0, Size * Size)
            .Select(i => (Panel(i), new PanelPlacement(new GridPosition(i % Size * 2, i / Size * 2 + 1), CrossOffset.None, PanelOutline.None)))
            .Concat(Enumerable.Range(0, Count * 2).Select(i => (Transfer(i), new PanelPlacement(new GridPosition(i % Size * 2 + 1, i / Size * 2), CrossOffset.None, PanelOutline.None))))
            .ToDictionary(p => p.Item1, p => p.Item2));

    public async ValueTask InitializeAsync()
    {
        // 格子（通常パネル）の先頭の 200枚に受け渡しパネルを1枚ずつ付け、前の 100枚を装置、あとの 100枚をステーションにする。AGV は 300枚めから並べる
        var options = Database;
        var map = await MapDatabase.OpenAsync(b => Databases.Configure(b, options, MapDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        await map.PublishAsync(MapSnapshot.Create(
            Enumerable.Range(0, Size * Size).Select(i => new Panel(Panel(i), PanelType.Normal, false))
                .Concat(Enumerable.Range(0, Count * 2).Select(i => new Panel(Transfer(i), PanelType.Transfer, false))),
            Grid.Edges(Size).Select(e => new Connection(new PanelId(e.From), new PanelId(e.To), Grid.DistanceMm, new Heading(e.Heading), OneWay: false))
                .Concat(Enumerable.Range(0, Count * 2).Select(i => new Connection(Panel(i), Transfer(i), Grid.DistanceMm, new Heading(45), OneWay: false))),
            drawing: Drawing()).Snapshot!, TestContext.Current.CancellationToken);

        var traffic = await TrafficDatabase.OpenAsync(b => Databases.Configure(b, options, TrafficDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        await traffic.AddAgvTypeAsync("small", new AgvMotion(500, 250, 90), Token);
        var dispatching = await DispatchingDatabase.OpenAsync(b => Databases.Configure(b, options, DispatchingDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        await dispatching.AddAgvTypeAsync("small", goChargeBelowPercent: ChargePercent.Default, resumeAtPercent: ChargePercent.Default, Token);
        for (var i = 0; i < Count; i++)
        {
            await traffic.AddAgvAsync(new AgvSerialNumber($"AGV-{i + 1:D3}"), "small", Token);
            await dispatching.AddAgvAsync(new AgvSerialNumber($"AGV-{i + 1:D3}"), "small", Carrier, Token);
        }

        var devices = await EquipmentDatabase.OpenAsync(b => Databases.Configure(b, options, EquipmentDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), Token);
        var consumables = await ConsumablesDatabase.OpenAsync(b => Databases.Configure(b, options, ConsumablesDatabase.Schema), (c, t) => Databases.InitializeAsync(c, options, t), devices, Token);
        await consumables.AddProcessTypeAsync(new ProcessTypeId("P"), Token);
        await consumables.AddKindAsync(new ConsumableKindSettings(ConsumableKind.GrinderWheel, new ProcessTypeId("P"), new CarrierCarriage(Carrier, 1)), Token);
        await consumables.AddVarietyAsync(Variety, ConsumableKind.GrinderWheel, Token);
        for (var i = 0; i < Count; i++)
        {
            await devices.AddAsync(new DeviceRegistration(Device(i), Transfer(i), new DeviceKind("D")), new HashSet<PanelId> { Transfer(i) }, Token);
            await consumables.AddDeviceAsync(new DeviceLayout(Device(i), Transfer(i), [10]), Token);
            await devices.AddAsync(new StationRegistration(Station(i), Transfer(Count + i)), new HashSet<PanelId> { Transfer(Count + i) }, Token);
            await consumables.AddStationAsync(new StationLayout(Station(i), Transfer(Count + i), [ConsumableKind.GrinderWheel]), Token);
        }

        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true);
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, NullLoggerFactory.Instance, Token);
        for (var i = 0; i < Count; i++)
        {
            // オートにして位置リセットを終え、充電残量を知らせる（搬送を割り当てられる AGV にする）
            var agv = new AgvSerialNumber($"AGV-{i + 1:D3}");
            await _system.Dispatching.ChangeControlStatusAsync(agv, ControlStatus.Auto, PositionReset.To(Panel(Count * 3 + i), new Heading(90)), Token);
            var link = new AgvLink(_system.Traffic);
            var reset = Assert.Single(await link.TakeCommandsAsync(agv, -1, Token));
            await link.ReportAsync(agv, new AgvPositionResetCompletedReport(reset.Number), Token);
            await link.ReportAsync(agv, new AgvBatteryReport(100), Token);
            for (var n = 0; n < StockPerStation; n++)
            {
                _system.Consumables.RegisterConsumable(new ConsumableId($"C-{i:D3}-{n:D2}"), Variety, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station(i)));
            }
        }

        var builder = WebApplication.CreateSlimBuilder();
        FlowHubSystem.AddScreenServices(builder.Services, Database);
        builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
        builder.Services.AddSingleton<IScreenBroadcast, SerializingBroadcast>();
        _app = builder.Build();
        _system.MapEndpoints(_app);
        await _system.AfterWorkAsync(Token);
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }

        _system?.Dispose();
        await DeleteDirectoryAsync(_directory);
    }

    /// <summary>
    /// 測り終えたあとの後片づけ。続きの処理（実時間のタイマーで動くもの）が、止めたあとも少しのあいだ DB のファイルを開いていることがあるので、
    /// 消せるまで少し待って、やり直す（重い機械で、後片づけだけが落ちて、測った結果が読めなくなっていた）。
    /// </summary>
    private static async Task DeleteDirectoryAsync(string directory)
    {
        for (var attempt = 1; ; attempt++)
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(directory, recursive: true);
                return;
            }
            catch (IOException) when (attempt < 100)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200));
            }
        }
    }

    private async Task<TimeSpan> MeasureAsync(Func<Task> work)
    {
        var watch = Stopwatch.StartNew();
        await work();
        await _system!.AfterWorkAsync(Token);
        watch.Stop();
        return watch.Elapsed;
    }

    [Fact]
    public async Task 状態が変わってから画面へ送る形にするまでが1秒以内()
    {
        var system = _system!;
        var times = new List<TimeSpan>();
        for (var i = 0; i < 20; i++)
        {
            // ステーションに入庫した（在庫と消耗品の一覧が変わる）
            var id = new ConsumableId($"N-{i:D2}");
            times.Add(await MeasureAsync(() =>
            {
                system.Consumables.RegisterConsumable(id, Variety, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station(i)));
                return Task.CompletedTask;
            }));
        }

        var slowest = times.Skip(1).Max(); // 初めの1回（JIT）は数えない
        output.WriteLine($"画面へ送るまで（AGV・装置・ステーション {Count}台、在庫 {Count * StockPerStation}個）：最大 {slowest.TotalMilliseconds:F0}ms、送った JSON {((SerializingBroadcast)_app!.Services.GetRequiredService<IScreenBroadcast>()).Bytes / 1024}KB");
        Assert.True(slowest <= Target, $"状態が変わってから画面へ送る形にするまで、最大 {slowest.TotalMilliseconds:F0}ms かかりました（目標 {Target.TotalMilliseconds:F0}ms 以内）。");
    }

    [Fact]
    public async Task 画面の操作の結果が返るまでが1秒以内()
    {
        // 窓口は、操作そのものが終わったら結果を返し、続きの処理（イベントを届けた先の判断、画面へ送る様子）は返したあとに行う
        var system = _system!;
        await system.Dispatching.StartAsync(Token);
        await system.AfterWorkAsync(Token);
        var operations = new List<TimeSpan>();
        var continuations = new List<TimeSpan>();
        var watch = new Stopwatch();

        // 続きの処理の内訳：イベントを届けた先（購読者）ごとの時間。届けるたびに Activity が作られるので、それを集める
        var handlers = new Dictionary<string, (int Count, double Milliseconds)>();
        var measuring = false;
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == InProcessEvents.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (!measuring)
                {
                    return;
                }

                lock (handlers)
                {
                    var (count, milliseconds) = handlers.GetValueOrDefault(activity.DisplayName);
                    handlers[activity.DisplayName] = (count + 1, milliseconds + activity.Duration.TotalMilliseconds);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        for (var i = 0; i < 20; i++)
        {
            // ストッカーの設定（段取り替え）。続きの処理で、不足を判断し直して、届ける搬送を頼み、AGV を割り当てる
            var device = Device(i);
            watch.Restart();
            await system.Consumables.SetStockerSettingAsync(device, new Dictionary<VarietyId, int> { [Variety] = 3 }, Token);
            operations.Add(watch.Elapsed);
            measuring = i > 0; // 初めの1回（JIT）は数えない
            watch.Restart();
            await system.AfterWorkAsync(Token);
            continuations.Add(watch.Elapsed);
            measuring = false;
        }

        var slowest = operations.Skip(1).Max(); // 初めの1回（JIT）は数えない
        output.WriteLine(
            $"画面の操作（ストッカーの設定、AGV・装置・ステーション {Count}台）：最大 {slowest.TotalMilliseconds:F0}ms。" +
            $"返したあとの続きの処理（目標なし。記録だけ）：最大 {continuations.Skip(1).Max().TotalMilliseconds:F0}ms、頼んだ搬送 {system.Dispatching.ListTransports().Count}件");
        var total = continuations.Skip(1).Sum(time => time.TotalMilliseconds);
        var delivered = handlers.Values.Sum(value => value.Milliseconds);
        output.WriteLine($"続きの処理の内訳（2回目から19回の合計 {total:F0}ms。イベントを届けた先ごと、時間の長い順）：");
        foreach (var (name, (count, milliseconds)) in handlers.OrderByDescending(pair => pair.Value.Milliseconds).Take(10))
        {
            output.WriteLine($"  {milliseconds,7:F0}ms（{milliseconds / total,4:P0}） {count,4}回  {name}");
        }

        output.WriteLine($"  {total - delivered,7:F0}ms（{(total - delivered) / total,4:P0}）       イベントを届けた先のほか（画面へ送る様子を作って送る、など）");
        Assert.True(slowest <= Target, $"画面の操作の結果が返るまで、最大 {slowest.TotalMilliseconds:F0}ms かかりました（目標 {Target.TotalMilliseconds:F0}ms 以内）。");
    }
}
