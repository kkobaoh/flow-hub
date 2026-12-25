using System.Text.Json;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using FlowHub.Gateway.Agv;
using FlowHub.Api.Composition;
using FlowHub.Api.Composition.Screens;
using FlowHub.Api.Database;
using FlowHub.Simulator;
using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Infrastructure;
using FlowHub.Identity.Contracts;
using FlowHub.Identity.Infrastructure;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Infrastructure;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Infrastructure;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>
/// 組み立て（起動して DB を開き、各コンテキストをつなぎ、AGV との通信の窓口を開く）のテスト。起動と、設定の読み込み。DB は一時フォルダーの SQLite。
/// </summary>
public sealed class FlowHubSystemTests : FlowHubSystemTestBase
{
    [Fact]
    public async Task 最初の管理者を作る前に初期パスワードがなければ理由を記録して起動を中止する()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions());
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token));
        Assert.Contains(_logs.Entries, entry => entry.Level == LogLevel.Error && entry.Message.Contains("Identity:SetupPassword", StringComparison.Ordinal));
        Assert.False(File.Exists(Path.Combine(_directory, "traffic.db")));
    }

    [Fact]
    public async Task 初期設定の完了後は初期パスワードを外して再起動できる()
    {
        var configuration = new ConfigurationManager();
        configuration["Database:Provider"] = "Sqlite";
        configuration["Database:SqliteDirectory"] = _directory;
        configuration["Identity:SetupPassword"] = "test-only-setup-password";
        using (await FlowHubSystem.StartAsync(FlowHubSettings.Read(configuration, _directory), TimeProvider.System, _loggerFactory, Token))
        {
            // 最初の管理者の作成と一緒に保存する完了記録を用意する。
            using var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={Path.Combine(_directory, "identity.db")}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "INSERT INTO setup_completion (Id) VALUES (1)";
            command.ExecuteNonQuery();
        }

        configuration["Identity:SetupPassword"] = null;
        _system = await FlowHubSystem.StartAsync(FlowHubSettings.Read(configuration, _directory), TimeProvider.System, _loggerFactory, Token);
        Assert.DoesNotContain(_logs.Entries, entry => entry.Message.Contains("test-only-setup-password", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 交通整理と配車の両方に登録されているAGVだけを登録し食い違いを警告としてログに残し画面で知らせる()
    {
        await SeedAsync(trafficAgvs: [Agv1, Agv2], dispatchingAgvs: [Agv1, Agv3]);

        var system = await StartAsync();

        Assert.Equal(Agv1, system.Traffic.GetAgv(Agv1).Id);
        Assert.Throws<InvalidOperationException>(() => system.Traffic.GetAgv(Agv2)); // 登録していない
        Assert.Throws<InvalidOperationException>(() => system.Traffic.GetAgv(Agv3));
        var warnings = _logs.Entries.Where(e => e.Level == LogLevel.Warning).Select(e => e.Message).ToArray();
        Assert.Contains(warnings, m => m.Contains("AG0002", StringComparison.Ordinal) && m.Contains("配車", StringComparison.Ordinal));
        Assert.Contains(warnings, m => m.Contains("AG0003", StringComparison.Ordinal) && m.Contains("交通整理", StringComparison.Ordinal));

        var notices = system.Notices.Recent;
        Assert.All(notices, n => Assert.Equal("AGV の登録が食い違っています", n.Title.Japanese));
        Assert.Contains(notices, n => n.Detail.Japanese.Contains("AG0002", StringComparison.Ordinal) && n.Detail.Japanese.Contains("走行", StringComparison.Ordinal));
        Assert.Contains(notices, n => n.Detail.Japanese.Contains("AG0003", StringComparison.Ordinal) && n.Detail.Japanese.Contains("配車", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 保存してあるコントロールステータスでAGVを登録する()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);

        var system = await StartAsync();

        Assert.Equal(ControlStatus.Detached, system.Traffic.GetAgv(Agv1).Control); // 新しく登録した AGV は切り離しから
    }

    [Fact]
    public async Task AGVからの通知のあとにイベントを届けて配車が搬送を割り当てる()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync(startOnLaunch: true);
        var client = await ServeAsync(system);
        await system.Dispatching.RequestTransportAsync(new TransportOrder("test", ["C-1"], S, "station-1", D, "device-1", CarrierX, TransportPriority.Unranked, DateTimeOffset.MaxValue), Token);

        // 切り離しから、A に置いてオートに戻す（位置リセットの完了の通知は HTTP で届く）
        await system.Dispatching.ChangeControlStatusAsync(Agv1, ControlStatus.Auto, PositionReset.To(new PanelId("A"), new Heading(0)), Token);
        var reset = (await CommandsAsync(client, -1)).Single()!;
        using var notified = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent($$"""{ "type": "positionResetCompleted", "number": {{reset["number"]}} }""", Encoding.UTF8, "application/json"),
            Token);

        // 充電残量の通知が届くまでは、搬送を割り当てない
        Assert.Empty(await CommandsAsync(client, (long)reset["number"]!));
        using var battery = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent("""{ "type": "battery", "percent": 90 }""", Encoding.UTF8, "application/json"),
            Token);
        var commands = await CommandsAsync(client, (long)reset["number"]!);

        Assert.Equal(HttpStatusCode.NoContent, notified.StatusCode);
        Assert.Equal("motion", (string?)commands.Single()!["type"]); // 充電残量の通知を配車が受けて、S へ向かわせた
    }

    [Fact]
    public async Task 切り離しの間に充電残量が届いていても位置リセットを終えたら搬送を割り当てる()
    {
        await SeedAsync(trafficAgvs: [Agv1], dispatchingAgvs: [Agv1]);
        var system = await StartAsync(startOnLaunch: true);
        var client = await ServeAsync(system);
        await system.Dispatching.RequestTransportAsync(new TransportOrder("test", ["C-1"], S, "station-1", D, "device-1", CarrierX, TransportPriority.Unranked, DateTimeOffset.MaxValue), Token);

        // AGV（シミュレーター）は、起動したら、切り離しのうちに充電残量を知らせる
        using var early = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent("""{ "type": "battery", "percent": 100 }""", Encoding.UTF8, "application/json"),
            Token);
        await system.Dispatching.ChangeControlStatusAsync(Agv1, ControlStatus.Auto, PositionReset.To(new PanelId("A"), new Heading(0)), Token);
        var reset = (await CommandsAsync(client, -1)).Single()!;
        using var notified = await client.PostAsync(
            new Uri("/agv/AG0001/notifications", UriKind.Relative),
            new StringContent($$"""{ "type": "positionResetCompleted", "number": {{reset["number"]}} }""", Encoding.UTF8, "application/json"),
            Token);
        var commands = await CommandsAsync(client, (long)reset["number"]!);

        Assert.Equal("motion", (string?)commands.Single()!["type"]);
    }

    [Fact]
    public void 設定をappsettingsの形から読む()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Database:Provider"] = "Sqlite",
            ["Database:SqliteDirectory"] = "dev-data",
            ["Traffic:Planning:Horizon"] = "00:05:00",
            ["Traffic:AgvEndpoints:CommandWait"] = "00:00:30",
            ["Simulator:DeviceTransferDelay"] = "00:00:12",
            ["Simulator:ReplenishmentStation"] = "ST0002",
            ["System:StartOnLaunch"] = "true",
        }).Build();

        var settings = FlowHubSettings.Read(configuration, contentRoot: _directory);

        Assert.Equal(DatabaseProvider.Sqlite, settings.Database.Provider);
        Assert.Equal("dev-data", settings.Database.SqliteDirectory);
        Assert.Equal(TimeSpan.FromMinutes(5), settings.Planning.Horizon);
        Assert.Equal(TimeSpan.FromMilliseconds(200), settings.Planning.ImprovementBudget); // 書いていないものは既定値
        Assert.Equal(TimeSpan.FromSeconds(30), settings.AgvEndpoints.CommandWait);
        Assert.Equal(TimeSpan.FromSeconds(12), settings.Simulator.DeviceTransferDelay);
        Assert.Equal(TimeSpan.FromSeconds(10), settings.Simulator.StationTransferDelay);
        Assert.Equal("ST0002", settings.Simulator.ReplenishmentStation);
        Assert.True(settings.StartOnLaunch);
        Assert.False(FlowHubSettings.Read(new ConfigurationBuilder().Build(), _directory).StartOnLaunch); // 書かなければ停止から
    }

    [Theory]
    [InlineData("Traffic:Planning:Horizon", "0")]
    [InlineData("Traffic:Planning:ImprovementBudget", "-00:00:01")]
    [InlineData("Traffic:Planning:EmergencyStopReplanDelay", "abc")]
    [InlineData("Traffic:Planning:WaitCycleDelay", "00:00:00")]
    [InlineData("Traffic:Planning:ChargeStartGrace", "十秒")]
    [InlineData("Traffic:AgvEndpoints:CommandWait", "0")]
    [InlineData("Consumables:PlateAnswerTimeout", "-1")]
    public void 全台の計画とコマンドを待つ時間とプレートの応答を待つ時間も0以下か読めなければ既定で動き書いた値を覚える(string key, string written)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [key] = written }).Build();

        var settings = FlowHubSettings.Read(configuration, _directory);

        var rejected = Assert.IsType<TimeoutSetting.Rejected>(Assert.Single(settings.TimeoutSettings, s => s.Key == key));
        Assert.Equal(written, rejected.Written);
        var planning = new TrafficPlanningOptions();
        Assert.Equal(
            (planning.Horizon, planning.ImprovementBudget, planning.EmergencyStopReplanDelay, planning.WaitCycleDelay, planning.ChargeStartGrace),
            (settings.Planning.Horizon, settings.Planning.ImprovementBudget, settings.Planning.EmergencyStopReplanDelay, settings.Planning.WaitCycleDelay, settings.Planning.ChargeStartGrace));
        Assert.Equal(new AgvEndpointOptions().CommandWait, settings.AgvEndpoints.CommandWait);
        Assert.Equal(TimeSpan.FromMinutes(5), settings.PlateAnswerTimeout.Timeout);
    }

    [Fact]
    public void プレートの応答を待つ時間を設定から読み書いていなければ5分にする()
    {
        Assert.Equal(TimeSpan.FromMinutes(5), FlowHubSettings.Read(new ConfigurationBuilder().Build(), _directory).PlateAnswerTimeout.Timeout);
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Consumables:PlateAnswerTimeout"] = "00:02:00" }).Build();
        Assert.Equal(TimeSpan.FromMinutes(2), FlowHubSettings.Read(configuration, _directory).PlateAnswerTimeout.Timeout);
    }

    [Fact]
    public void AGVとの通信が切れたとみなす時間は1つのキーだけを読み全台の計画の側のキーは使わないキーとして覚える()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Traffic:ContactLossAfter"] = "00:01:30",
            ["Traffic:Planning:ContactLossAfter"] = "00:00:05",
        }).Build();

        var settings = FlowHubSettings.Read(configuration, _directory);

        Assert.Equal(TimeSpan.FromSeconds(90), settings.AgvContactLoss.Timeout);
        Assert.Equal(["Traffic:Planning:ContactLossAfter"], settings.UnusedKeys);
        Assert.Empty(FlowHubSettings.Read(new ConfigurationBuilder().Build(), _directory).UnusedKeys);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task 画面のメッセージを残す件数が1より小さければ起動を止める(int capacity)
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), NoticeCapacity: capacity, HasSetupPassword: true);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token));
    }

    [Fact]
    public async Task 使わないキーとプレートの応答を待つ時間の誤りを起動のときに管理者へ知らせる()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            PlateAnswerTimeout = TimeoutSetting.PlateAnswer("0"),
            UnusedKeys = ["Traffic:Planning:ContactLossAfter"],
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromMinutes(5), _system.Consumables.PlateAnswerTimeout);
        var notices = _system.Notices.Recent.Where(n => n.Title.Japanese == "設定の誤り").ToArray();
        Assert.Contains(notices, n => n.Detail.Japanese.Contains("Consumables:PlateAnswerTimeout", StringComparison.Ordinal));
        Assert.Contains(notices, n => n.Detail.Japanese.Contains("Traffic:Planning:ContactLossAfter", StringComparison.Ordinal) && n.Detail.Japanese.Contains("使わない", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null, 10)]
    [InlineData("00:00:30", 30)]
    public void 外部との通信のタイムアウトを設定から読み書いていなければ10秒にする(string? written, int seconds)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["External:CallTimeout"] = written }).Build();

        var setting = FlowHubSettings.Read(configuration, _directory).ExternalCallTimeout;

        Assert.Equal(TimeSpan.FromSeconds(seconds), setting.Timeout);
        Assert.IsType<TimeoutSetting.Accepted>(setting);
    }

    [Theory]
    [InlineData("00:00:00")]
    [InlineData("-00:00:05")]
    [InlineData("十秒")]
    [InlineData("100.00:00:00")] // 待てる時間（約49日）を超える
    public void 外部との通信のタイムアウトが0以下か読めなければ10秒にして書いた値を覚える(string written)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["External:CallTimeout"] = written }).Build();

        var setting = FlowHubSettings.Read(configuration, _directory).ExternalCallTimeout;

        Assert.Equal(TimeSpan.FromSeconds(10), setting.Timeout);
        Assert.Equal(written, Assert.IsType<TimeoutSetting.Rejected>(setting).Written);
    }

    [Theory]
    [InlineData(null, 30)]
    [InlineData("00:01:00", 60)]
    [InlineData("0", 30)]
    public void ステーションが出すIDを待つ時間を設定から読み書いていないか誤りなら30秒にする(string? written, int seconds)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Station:PickTimeout"] = written }).Build();

        Assert.Equal(TimeSpan.FromSeconds(seconds), FlowHubSettings.Read(configuration, _directory).StationPickTimeout.Timeout);
    }

    [Fact]
    public async Task ステーションが出すIDを待つ時間を消耗品の管理に渡し誤りならログと画面で知らせる()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            StationPickTimeout = TimeoutSetting.StationPick("-00:00:01"),
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromSeconds(30), _system.Consumables.PickTimeout);
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title.Japanese == "設定の誤り");
        Assert.Contains("Station:PickTimeout", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("30 秒待ちます", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 300)]
    [InlineData("00:10:00", 600)]
    [InlineData("abc", 300)]
    public void 受け渡しが終わらないと知らせるまでの時間を設定から読み書いていないか誤りなら5分にする(string? written, int seconds)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Dispatching:TransferOverdueAfter"] = written }).Build();

        Assert.Equal(TimeSpan.FromSeconds(seconds), FlowHubSettings.Read(configuration, _directory).TransferOverdue.Timeout);
    }

    [Fact]
    public async Task 受け渡しが終わらないと知らせるまでの時間を配車に渡し誤りならログと画面で知らせる()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            TransferOverdue = TimeoutSetting.TransferOverdue("0"),
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromMinutes(5), _system.Dispatching.TransferOverdueAfter);
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title.Japanese == "設定の誤り");
        Assert.Contains("Dispatching:TransferOverdueAfter", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("300 秒を過ぎても", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 3600)]
    [InlineData("00:30:00", 1800)]
    [InlineData("abc", 3600)]
    public void 補充が入庫されないと知らせるまでの時間を設定から読み書いていないか誤りなら60分にする(string? written, int seconds)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Consumables:ReplenishmentOverdueAfter"] = written }).Build();

        Assert.Equal(TimeSpan.FromSeconds(seconds), FlowHubSettings.Read(configuration, _directory).ReplenishmentOverdue.Timeout);
    }

    [Theory]
    [InlineData(null, 3600)]
    [InlineData("00:30:00", 1800)]
    [InlineData("0", 3600)]
    public void 出庫が終わらないと知らせるまでの時間を設定から読み書いていないか誤りなら60分にする(string? written, int seconds)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Consumables:ShipmentOverdueAfter"] = written }).Build();
        var settings = FlowHubSettings.Read(configuration, _directory);

        Assert.Equal(TimeSpan.FromSeconds(seconds), settings.ShipmentOverdue.Timeout);
        Assert.Contains(settings.ShipmentOverdue, settings.TimeoutSettings); // 誤りを、起動のときに知らせる
    }

    [Fact]
    public async Task 補充が入庫されないと知らせるまでの時間を消耗品の管理に渡し誤りならログと画面で知らせる()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            ReplenishmentOverdue = TimeoutSetting.ReplenishmentOverdue("-1"),
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromMinutes(60), _system.Consumables.ReplenishmentOverdueAfter);
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title.Japanese == "設定の誤り");
        Assert.Contains("Consumables:ReplenishmentOverdueAfter", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("3600 秒たっても", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 60)]
    [InlineData("00:02:00", 120)]
    [InlineData("0", 60)]
    [InlineData("abc", 60)]
    public void ステーションが出すIDを返さなかったときに判断し直すまでの時間を設定から読み書いていないか誤りなら1分にする(string? written, int seconds)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Station:PickRetryAfter"] = written }).Build();

        Assert.Equal(TimeSpan.FromSeconds(seconds), FlowHubSettings.Read(configuration, _directory).StationPickRetry.Timeout);
    }

    [Fact]
    public async Task ステーションが出すIDを返さなかったときに判断し直すまでの時間を消耗品の管理に渡し誤りならログと画面で知らせる()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            StationPickRetry = TimeoutSetting.StationPickRetry("-1"),
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromMinutes(1), _system.Consumables.PickRetryAfter);
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title.Japanese == "設定の誤り");
        Assert.Contains("Station:PickRetryAfter", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("60 秒後に", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null, 60)]
    [InlineData("00:02:00", 120)]
    [InlineData("0", 60)]
    [InlineData("abc", 60)]
    public void 通信が切れているおそれにするまでの時間を設定から読み書いていないか誤りなら60秒にする(string? written, int seconds)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Traffic:ContactLossAfter"] = written }).Build();

        Assert.Equal(TimeSpan.FromSeconds(seconds), FlowHubSettings.Read(configuration, _directory).AgvContactLoss.Timeout);
    }

    [Fact]
    public async Task 通信が切れているおそれにするまでの時間を交通整理に渡し誤りならログと画面で知らせる()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            AgvContactLoss = TimeoutSetting.AgvContactLoss("-1"),
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromSeconds(60), _system.Traffic.ContactLossAfter);
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title.Japanese == "設定の誤り");
        Assert.Contains("Traffic:ContactLossAfter", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains("60 秒", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 通信が切れているおそれにするまでの時間を設定どおりに渡す()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            AgvContactLoss = TimeoutSetting.AgvContactLoss("00:03:00"),
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromMinutes(3), _system.Traffic.ContactLossAfter);
    }

    [Fact]
    public async Task ステーションが出すIDを返さなかったときに判断し直すまでの時間を設定どおりに渡す()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            StationPickRetry = TimeoutSetting.StationPickRetry("00:03:00"),
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromMinutes(3), _system.Consumables.PickRetryAfter);
    }

    [Fact]
    public async Task 補充が入庫されないまま時間がたったら次の操作を待たずに画面で知らせる()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(new DateTimeOffset(2026, 12, 11, 9, 0, 0, TimeSpan.Zero));
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            ReplenishmentOverdue = TimeoutSetting.ReplenishmentOverdue("00:10:00"),
        };
        _system = await FlowHubSystem.StartAsync(settings, time, _loggerFactory, Token);
        _system.Consumables.RegisterProcessType(new ProcessTypeId("drill-9"));
        _system.Consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, new ProcessTypeId("drill-9"), new CarrierCarriage(new CarrierTypeId("X"), 2)));
        _system.Consumables.RegisterVariety(new VarietyId("V-9"), ConsumableKind.GrinderWheel);
        await _system.Consumables.RequestReplenishmentAsync(new VarietyId("V-9"), 2, Token);

        time.Advance(TimeSpan.FromMinutes(10));
        await _system.Consumables.WhenTimersIdleAsync();

        var notice = Assert.Single(_system.Notices.Recent, n => n.Title.Japanese == "補充が入庫されません");
        Assert.Contains("V-9", notice.Detail.Japanese, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 再起動したらAGVの中にあった消耗品を所在不明にしてログと画面で知らせほかの消耗品は戻す()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true);
        using (var first = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token))
        {
            first.Consumables.RegisterStation(new StationLayout(new StationSerialNumber("ST0009"), new PanelId("S"), [ConsumableKind.GrinderWheel]));
            first.Consumables.RegisterProcessType(new ProcessTypeId("drill-9"));
            first.Consumables.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, new ProcessTypeId("drill-9"), new CarrierCarriage(new CarrierTypeId("X"), 2)));
            first.Consumables.RegisterVariety(new VarietyId("V-9"), ConsumableKind.GrinderWheel);
            first.Consumables.RegisterConsumable(new ConsumableId("T-1"), new VarietyId("V-9"), ConsumableKind.GrinderWheel, ConsumableCondition.New, new OnAgv(new TransportId(3)));
            first.Consumables.RegisterConsumable(new ConsumableId("T-2"), new VarietyId("V-9"), ConsumableKind.GrinderWheel, ConsumableCondition.New, new LostLocation());
        }

        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(new LostLocation(), _system.Consumables.GetConsumable(new ConsumableId("T-1")).Location);
        Assert.True(_system.Consumables.TryGetConsumable(new ConsumableId("T-2"), out _));
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title.Japanese == "再起動したので、AGV の中にあった消耗品を所在不明にしました");
        Assert.Contains("T-1", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains(_logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("T-1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 再起動したらAGVが積んでいたプレートの頼みを終えてログと画面で知らせる()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true);
        var device = new DeviceSerialNumber("DP");
        var station = new StationSerialNumber("ST0009");
        var equipment = await EquipmentDatabase.OpenAsync(
            builder => Databases.Configure(builder, Database, EquipmentDatabase.Schema),
            (context, cancellationToken) => Databases.InitializeAsync(context, Database, cancellationToken),
            Token);
        await equipment.AddAsync(new DeviceRegistration(device, new PanelId("D"), new DeviceKind("K")), new HashSet<PanelId> { new("D") }, Token);
        await equipment.AddAsync(new StationRegistration(station, new PanelId("S")), new HashSet<PanelId> { new("S") }, Token);
        var store = await ConsumablesDatabase.OpenAsync(
            builder => Databases.Configure(builder, Database, ConsumablesDatabase.Schema),
            (context, cancellationToken) => Databases.InitializeAsync(context, Database, cancellationToken),
            equipment,
            Token);
        await store.AddProcessTypeAsync(new ProcessTypeId("drill-9"), Token);
        await store.AddKindAsync(new ConsumableKindSettings(ConsumableKind.GrinderWheel, new ProcessTypeId("drill-9"), new CarrierCarriage(new CarrierTypeId("X"), 2)), Token);
        await store.AddVarietyAsync(new VarietyId("V-9"), ConsumableKind.GrinderWheel, Token);
        await store.AddPlateTypeAsync(new PlateTypeSettings(new PlateTypeId("PL"), 5), Token);
        await store.AddDeviceAsync(new DeviceLayout(device, new PanelId("D"), [], PlatePlaces: 2), Token);
        await store.AddStationAsync(new StationLayout(station, new PanelId("S"), [ConsumableKind.GrinderWheel]), Token);
        using (var first = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token))
        {
            first.Consumables.RegisterConsumable(new ConsumableId("T-1"), new VarietyId("V-9"), ConsumableKind.GrinderWheel, ConsumableCondition.New, new OnAgv(new TransportId(3)));
        }

        // AGV が積んで届ける途中だったプレートの頼み（搬送 3 で積んだ）
        store.SavePlateRequest(new PlateRequestRecord(
            new PlateRequestId(12), new DeviceSerialNumber("DP"), 2, new StationSerialNumber("ST0009"), new PlateTypeId("PL"), [new PlaceCount(new VarietyId("V-9"), 1)], [],
            DateTimeOffset.UnixEpoch, PlateRequestStage.Made, [new ConsumableId("T-1")], UnansweredNoticed: false) { Delivery = PlateDelivery.By(new TransportId(3)) });

        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Null(_system.Consumables.PlateRequest(new PlateRequestId(12)));
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title.Japanese == "再起動したので、AGV が積んでいたプレートを所在不明にしました");
        Assert.Contains("DP", notice.Detail.Japanese, StringComparison.Ordinal);
        Assert.Contains(_logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("プレート 12", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 外部との通信のタイムアウトを消耗品の管理に渡す()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            ExternalCallTimeout = TimeoutSetting.ExternalCall("00:00:30"),
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromSeconds(30), _system.Consumables.ExternalCallTimeout);
        Assert.DoesNotContain(_system.Notices.Recent, n => n.Title.Japanese == "設定の誤り");
    }

    [Fact]
    public async Task 外部との通信のタイムアウトの設定が誤っていたら10秒で動きログと画面で知らせる()
    {
        var settings = new FlowHubSettings(Database, new TrafficPlanningOptions(), new AgvEndpointOptions(), new SimulatorOptions(), HasSetupPassword: true)
        {
            ExternalCallTimeout = TimeoutSetting.ExternalCall("00:00:00"),
        };
        _system = await FlowHubSystem.StartAsync(settings, TimeProvider.System, _loggerFactory, Token);

        Assert.Equal(TimeSpan.FromSeconds(10), _system.Consumables.ExternalCallTimeout);
        Assert.Contains(_logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("External:CallTimeout", StringComparison.Ordinal));
        var notice = Assert.Single(_system.Notices.Recent, n => n.Title.Japanese == "設定の誤り");
        Assert.Contains("External:CallTimeout", notice.Detail.Japanese, StringComparison.Ordinal);
    }
}
