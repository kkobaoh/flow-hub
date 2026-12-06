using System.Text.Json;
using FlowHub.AgvSimulator;
using FlowHub.Api.Composition;
using FlowHub.Api.Database;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Gateway.Agv;
using FlowHub.Map.Contracts;
using FlowHub.Simulator;
using FlowHub.Traffic;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.LayoutSimulator;

/// <summary>流した結果の要約。</summary>
/// <param name="Simulated">流した時間（仮の時刻で）。</param>
/// <param name="ConsumablesUsed">装置が使い終えた消耗品の数（ならしの時間も含む）。</param>
/// <param name="Report">数えた結果（ならしの時間を除く）。</param>
internal sealed record RunSummary(string Name, TimeSpan Simulated, int ConsumablesUsed, RunReport Report);

/// <summary>
/// シナリオを、早送りで流す。本物と同じシステム（配車・交通整理・搬送計画・消耗品の管理）を、仮の時刻で組み立て、
/// AGV の動きと、装置・ステーション・上位システムのシミュレーターをつないで、次に何かが起きる時刻まで時刻を飛ばすのを繰り返す。
/// </summary>
/// <remarks>
/// 1つのスレッドから順に呼ぶので、同じシナリオは同じ結果になる。DB は、流すたびに作って消す SQLite のファイル。
/// </remarks>
internal static class SimulationRun
{
    /// <summary>流し始める仮の時刻（いつも同じにして、結果を再現できるようにする）。</summary>
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static async Task<RunSummary> RunAsync(Scenario scenario, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(loggers);
        scenario.Validate();

        var clock = new VirtualClock(Start);
        var directory = Directory.CreateTempSubdirectory("flowhub-layout-simulator-").FullName;
        try
        {
            var settings = new FlowHubSettings(
                new DatabaseOptions { Provider = DatabaseProvider.Sqlite, SqliteDirectory = directory },
                new TrafficPlanningOptions(),
                new AgvEndpointOptions(),
                new SimulatorOptions(),
                InitialDataPath: scenario.InitialData,
                StartOnLaunch: true,
                HasSetupPassword: true); // 画面は使わないが、起動の確かめを通すため
            using var system = await FlowHubSystem.StartAsync(settings, clock, loggers, cancellationToken).ConfigureAwait(false);

            var chargePanels = ChargePanelsOf(scenario.InitialData);
            var motion = scenario.Agv with { ChargePanels = chargePanels };
            var metrics = new RunMetrics(Start + TimeSpan.FromMinutes(scenario.WarmUpMinutes));
            system.Subscribe(() => new Listener<TransportCompleted>(e => metrics.Completed(e.Transport, clock.GetUtcNow())));
            system.Subscribe(() => new Listener<TransportCanceled>(e => metrics.Canceled(e.Transport, clock.GetUtcNow())));
            system.Subscribe(() => new Listener<WaitCycleDetected>(_ => metrics.WaitCycleDetected(clock.GetUtcNow())));
            system.Subscribe(() => new Listener<AgvEscaped>(_ => metrics.Escaped(clock.GetUtcNow())));
            var link = new AgvLink(system.Traffic);
            var agvs = new List<AgvBridge>();
            foreach (var placement in scenario.Agvs)
            {
                // 切り離しの AGV を、決めた場所に置いてオートに戻す（位置リセットのコマンドが AGV に届き、終えると充電残量も知らせる）
                var id = new AgvId(placement.Id);
                await system.Dispatching.ChangeControlStatusAsync(
                    id, ControlStatus.Auto, PositionReset.To(new PanelId(placement.Panel), new Heading(placement.Heading)), cancellationToken).ConfigureAwait(false);
                agvs.Add(new AgvBridge(id, link, new SimulatedAgv(motion, clock.GetUtcNow()), system.AfterWorkAsync));
            }

            var demand = scenario.Demand is { } demandSettings
                ? new DeviceDemand(system.Consumables, demandSettings, new Random(scenario.Seed), system.AfterWorkAsync)
                : null;
            var end = Start + TimeSpan.FromMinutes(scenario.WarmUpMinutes + scenario.MeasureMinutes);
            var placed = scenario.Agvs.Select(a => new AgvId(a.Id)).ToHashSet();
            while (true)
            {
                await SettleAsync(system, agvs, demand, clock, cancellationToken).ConfigureAwait(false);
                metrics.Observe(clock.GetUtcNow(), Observe(system, demand, placed, chargePanels));

                if (clock.GetUtcNow() >= end)
                {
                    break;
                }

                // 次に何かが起きる時刻（AGV が動作を終える、装置が使い終わる、タイマーの期限）まで飛ばす。何もなければ、終わりまで
                var next = agvs.Select(a => a.NextDue).Append(clock.NextDue).Append(demand?.NextDue).Where(due => due is not null).Min() ?? end;
                var target = next < end ? next : end;
                clock.AdvanceTo(target > clock.GetUtcNow() ? target : clock.GetUtcNow());
                await system.WhenSimulatorIdleAsync().ConfigureAwait(false); // 待ち時間が明けた通知は、別のスレッドで続くので、終わるのを待つ
                foreach (var agv in agvs)
                {
                    await agv.AdvanceAsync(clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                }
            }

            return new RunSummary(scenario.Name, clock.GetUtcNow() - Start, demand?.Used ?? 0, metrics.Finish(clock.GetUtcNow()));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // 途中で失敗したときは、DB のファイルをまだ使っていて消せないことがある。もとの失敗を隠さないよう、ここでは投げない
                // （OS の一時フォルダに残る。状態は、ほかに何も持っていない）
            }
        }
    }

    /// <summary>今の時刻のまま、やり取りが落ち着くまで回す（後始末をし、AGV にコマンドを渡し、すぐ出る通知を知らせ、装置に消耗品を使わせる）。</summary>
    private static async Task SettleAsync(FlowHubSystem system, List<AgvBridge> agvs, DeviceDemand? demand, VirtualClock clock, CancellationToken cancellationToken)
    {
        bool changed;
        do
        {
            cancellationToken.ThrowIfCancellationRequested();
            await system.AfterWorkAsync(cancellationToken).ConfigureAwait(false);
            changed = false;
            foreach (var agv in agvs)
            {
                changed |= await agv.TakeCommandsAsync(clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                changed |= await agv.AdvanceAsync(clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            }

            if (demand is not null)
            {
                changed |= await demand.StepAsync(clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            }
        }
        while (changed);
    }

    /// <summary>今の様子を、数えるための形にする。</summary>
    private static Observation Observe(FlowHubSystem system, DeviceDemand? demand, HashSet<AgvId> placed, string[] chargePanels)
    {
        var listings = system.Dispatching.ListTransports();
        var transports = listings.Select(t => new TransportObservation(t.Transport, t.NeededBy, t.Progress switch
        {
            AssignedTo { Stage: AssignedTransportStage.RaisingAtDestination } => TransportPhase.Unloaded,
            AssignedTo { Stage: AssignedTransportStage.Interrupted or AssignedTransportStage.InterruptedDuringTransfer } => TransportPhase.Interrupted,
            _ => TransportPhase.Underway,
        })).ToArray();

        // ものを載せているのは、搬送元で積み始めてから搬送先で降ろし終えるまでと、取りやめで積んだまま止まっている間
        var carrying = listings
            .Select(t => t.Progress)
            .OfType<AssignedTo>()
            .Where(a => a.Stage is AssignedTransportStage.TransferringAtSource or AssignedTransportStage.RaisingAtSource
                or AssignedTransportStage.MovingToDestination or AssignedTransportStage.LoweringAtDestination or AssignedTransportStage.TransferringAtDestination)
            .Select(a => a.Agv)
            .ToHashSet();
        var agvs = system.Traffic.ListAgvs()
            .Where(view => placed.Contains(view.Id))
            .Select(view => new AgvObservation(
                view.Id,
                AgvActivities.Of(
                    view,
                    onChargingPin: view.Position is KnownAgvPosition { Panel: var panel } && chargePanels.Contains(panel.Value, StringComparer.Ordinal),
                    loaded: carrying.Contains(view.Id) || system.Dispatching.IsLoaded(view.Id)),
                view.Waiting))
            .ToArray();

        // 装置が止まっている：スロットのある装置は取り込める新品がない品種がある、プレートは設定のある置き場所にプレートが置かれていない
        var noPlate = system.Consumables.ReadStatuses().Devices
            .Where(device => device.PlatePlaces.Any(place => place.Counts.Count > 0 && place.Plate is not PlacedPlacePlate))
            .Select(device => device.Device.Value);
        var starved = demand?.StarvedDevices().Select(device => device.Value) ?? [];
        return new Observation(transports, agvs, [.. starved.Concat(noPlate).Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>イベントを受けて、数える側へ伝える。</summary>
    private sealed class Listener<TEvent>(Action<TEvent> handle) : IEventSubscriber<TEvent>
        where TEvent : IIntegrationEvent
    {
        public Task HandleAsync(TEvent integrationEvent, CancellationToken cancellationToken)
        {
            handle(integrationEvent);
            return Task.CompletedTask;
        }
    }

    /// <summary>もとの構成のマップで、充電ピンのあるパネル（AGV の動きに渡す）。</summary>
    private static string[] ChargePanelsOf(string initialDataPath)
    {
        using var document = JsonDocument.Parse(File.ReadAllText(initialDataPath), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = document.RootElement;
        var map = root.TryGetProperty("map", out var nested) ? nested : root;
        return map.TryGetProperty("panels", out var panels)
            ? [.. panels.EnumerateArray()
                .Where(p => p.TryGetProperty("chargingPin", out var pin) && pin.ValueKind == JsonValueKind.True)
                .Select(p => p.GetProperty("id").GetString()!)]
            : [];
    }
}
