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
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.LayoutSimulator;

/// <summary>1つの案を流した結果。最後まで流せた（<see cref="RunSummary"/>）か、途中で失敗してやめた（<see cref="RunFailed"/>）か。</summary>
/// <param name="Name">案の名前。</param>
internal abstract record RunOutcome(string Name);

/// <summary>システムがエラーのログを出したので、流すのをやめた。数字は出さない（失敗のあとの数字は、信用できないため）。</summary>
/// <param name="Simulated">やめたところまでに流した時間（仮の時刻で）。</param>
/// <param name="Reason">最初に出たエラーのログ。</param>
internal sealed record RunFailed(string Name, TimeSpan Simulated, string Reason) : RunOutcome(Name);

/// <summary>最後まで流した結果の要約。</summary>
/// <param name="Simulated">流した時間（仮の時刻で）。</param>
/// <param name="ConsumablesUsed">装置が使い終えた消耗品の数（ならしの時間も含む）。</param>
/// <param name="Report">数えた結果（ならしの時間を除く）。</param>
internal sealed record RunSummary(string Name, TimeSpan Simulated, int ConsumablesUsed, RunReport Report) : RunOutcome(Name)
{
    /// <summary>入庫したワークの数（ならしの時間も含む）。</summary>
    public int WorksEntered { get; init; }
}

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

    public static Task<RunOutcome> RunAsync(Scenario scenario, ILoggerFactory loggers, CancellationToken cancellationToken) =>
        RunAsync(scenario, loggers, new ErrorWatch(), growth: null, cancellationToken);

    /// <param name="watch">システムが出したエラーのログの見張り。エラーのログが出たら、流すのをやめる。</param>
    /// <param name="growth">長時間の負荷試験で、増え方を測る（しないなら null）。</param>
    public static async Task<RunOutcome> RunAsync(Scenario scenario, ILoggerFactory loggers, ErrorWatch watch, GrowthWatch? growth, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(loggers);
        ArgumentNullException.ThrowIfNull(watch);
        scenario.Validate();
        using var watching = new WatchingLoggerFactory(loggers, watch);

        var clock = new VirtualClock(Start);
        var directory = Directory.CreateTempSubdirectory("flowhub-layout-simulator-").FullName;
        try
        {
            // 案で使わないステーションは、置かれていないものとして、もとの構成から外す
            var initialData = scenario.InitialData;
            if (scenario.Stations is not AllStations)
            {
                initialData = Path.Combine(directory, "initial-data.json");
                await File.WriteAllTextAsync(initialData, BaseConfiguration.WithStations(scenario.InitialData, scenario.Stations), cancellationToken).ConfigureAwait(false);
            }

            var settings = new FlowHubSettings(
                new DatabaseOptions { Provider = DatabaseProvider.Sqlite, SqliteDirectory = directory },
                scenario.ImprovePlans ? new TrafficPlanningOptions() : new TrafficPlanningOptions { ImprovementBudget = TimeSpan.Zero },
                new AgvEndpointOptions(),
                new SimulatorOptions { SpreadReplenishment = scenario.SpreadReplenishment },
                InitialDataPath: initialData,
                StartOnLaunch: true,
                HasSetupPassword: true, // 画面は使わないが、起動の確かめを通すため
                HistoryRetentionDays: scenario.HistoryRetentionDays);
            // 数え上げの購読は、起動の口で登録しておき、処理は数え上げの入れ物を作ってからつなぐ（登録は起動のときだけ。2026-12-21）
            var completed = new EventTap<TransportCompleted>();
            var canceled = new EventTap<TransportCanceled>();
            var waitCycles = new EventTap<WaitCycleDetected>();
            var escaped = new EventTap<AgvEscaped>();
            using var system = await FlowHubSystem.StartAsync(
                settings,
                clock,
                watching,
                subscriptions =>
                {
                    completed.Subscribe(subscriptions);
                    canceled.Subscribe(subscriptions);
                    waitCycles.Subscribe(subscriptions);
                    escaped.Subscribe(subscriptions);
                },
                cancellationToken).ConfigureAwait(false);

            var chargePanels = BaseConfiguration.ChargePanels(scenario.InitialData);
            var motion = scenario.Agv with { ChargePanels = chargePanels };
            var metrics = new RunMetrics(Start + TimeSpan.FromMinutes(scenario.WarmUpMinutes));
            completed.On(e =>
            {
                metrics.Completed(e.Transport, clock.GetUtcNow());
                growth?.Stall.Delivered(clock.GetUtcNow() - Start);
            });
            canceled.On(e => metrics.Canceled(e.Transport, clock.GetUtcNow()));
            waitCycles.On(_ => metrics.WaitCycleDetected(clock.GetUtcNow()));
            escaped.On(_ => metrics.Escaped(clock.GetUtcNow()));
            var link = new AgvLink(system.Traffic);
            var agvs = new List<AgvBridge>();
            foreach (var placement in scenario.Agvs)
            {
                // 切り離しの AGV を、決めた場所に置いてオートに戻す（位置リセットのコマンドが AGV に届き、終えると充電残量も知らせる）
                var id = new AgvSerialNumber(placement.SerialNumber);
                await system.Dispatching.ChangeControlStatusAsync(
                    id, ControlStatus.Auto, PositionReset.To(new PanelId(placement.Panel), new Heading(placement.Heading)), cancellationToken).ConfigureAwait(false);
                agvs.Add(new AgvBridge(id, link, new SimulatedAgv(motion, clock.GetUtcNow()), system.AfterWorkAsync));
            }

            var demand = scenario.Demand is { } demandSettings
                ? new DeviceDemand(system.Consumables, demandSettings, new Random(scenario.Seed), system.AfterWorkAsync)
                : null;

            // ワークは、消耗品とは別の乱数（種 + 1）を使う（ワークを足しても、消耗品の使う時間の並びが変わらないように）
            WorkDemand? works = null;
            if (scenario.Works is { } workSettings)
            {
                var workRandom = new Random(scenario.Seed + 1);
                system.UseWorkEquipmentTimings(device => workSettings.ProcessingTime(device.Value, workRandom), _ => workSettings.TakeOut.Sample(workRandom));
                works = new WorkDemand(system.WorkLedger, system.WorkSettings, workSettings, workRandom, system.AfterWorkAsync, clock.GetUtcNow());
            }
            var end = Start + TimeSpan.FromMinutes(scenario.WarmUpMinutes + scenario.MeasureMinutes);
            var placed = scenario.Agvs.Select(a => new AgvSerialNumber(a.SerialNumber)).ToHashSet();
            var nextObservation = Start;
            while (true)
            {
                await SettleAsync(system, agvs, demand, works, clock, cancellationToken).ConfigureAwait(false);
                if (watch.First is LoggedFailure failure)
                {
                    return new RunFailed(scenario.Name, clock.GetUtcNow() - Start, failure.Reason);
                }

                growth?.Observe(clock.GetUtcNow() - Start, directory);
                // 数字を集めるのは、全部の装置と AGV の様子を読むので重い。負荷試験では、仮の1分に1回だけにする（時間の割合は、1分の粗さになる）
                if (growth is null || clock.GetUtcNow() >= nextObservation || clock.GetUtcNow() >= end)
                {
                    metrics.Observe(clock.GetUtcNow(), Observe(system, demand, placed, chargePanels, countsWorks: works is not null));
                    nextObservation = clock.GetUtcNow() + TimeSpan.FromMinutes(1);
                    growth?.Stall.Observe(clock.GetUtcNow() - Start, system.Dispatching.ListTransports().Count, [.. system.Traffic.ListAgvs().Where(view => placed.Contains(view.Id))]);
                    if (growth?.Stall.Result is Stalled stalled)
                    {
                        return new RunFailed(scenario.Name, clock.GetUtcNow() - Start, stalled.Reason);
                    }
                }

                if (clock.GetUtcNow() >= end)
                {
                    break;
                }

                // 次に何かが起きる時刻（AGV が動作を終える、装置が使い終わる、タイマーの期限）まで飛ばす。何もなければ、終わりまで
                var next = agvs.Select(a => a.NextDue).Append(clock.NextDue).Append(demand?.NextDue).Append(works?.NextDue(clock.GetUtcNow())).Where(due => due is not null).Min() ?? end;
                var target = next < end ? next : end;
                clock.AdvanceTo(target > clock.GetUtcNow() ? target : clock.GetUtcNow());
                await system.WhenSimulatorIdleAsync().ConfigureAwait(false); // 待ち時間が明けた通知は、別のスレッドで続くので、終わるのを待つ
                foreach (var agv in agvs)
                {
                    await agv.AdvanceAsync(clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                }
            }

            return new RunSummary(scenario.Name, clock.GetUtcNow() - Start, demand?.Used ?? 0, metrics.Finish(clock.GetUtcNow())) { WorksEntered = works?.Entered ?? 0 };
        }
        catch (ScenarioMismatchException mismatch)
        {
            // シナリオが、もとの構成と合わない：この案を失敗にして、ほかの案は続ける（数字は出さない）
            return new RunFailed(scenario.Name, clock.GetUtcNow() - Start, mismatch.Message);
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
    private static async Task SettleAsync(FlowHubSystem system, List<AgvBridge> agvs, DeviceDemand? demand, WorkDemand? works, VirtualClock clock, CancellationToken cancellationToken)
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

            if (works is not null)
            {
                changed |= await works.StepAsync(clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
            }
        }
        while (changed);
    }

    /// <summary>今の様子を、数えるための形にする。</summary>
    private static Observation Observe(FlowHubSystem system, DeviceDemand? demand, HashSet<AgvSerialNumber> placed, string[] chargePanels, bool countsWorks)
    {
        var listings = system.Dispatching.ListTransports();
        var transports = listings.Select(t => new TransportObservation(t.Transport, t.NeededBy, t.Progress switch
        {
            AssignedTo { Stage: AssignedTransportStage.RaisingAtDestination } => TransportPhase.Unloaded,
            AssignedTo { Stage: AssignedTransportStage.Interrupted or AssignedTransportStage.InterruptedDuringTransfer } => TransportPhase.Interrupted,
            _ => TransportPhase.Underway,
        })
        {
            Kind = t.Requester == WorkTransportRequests.Requester ? TransportKind.Work : TransportKind.Consumable,
        }).ToArray();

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
        var observation = new Observation(transports, agvs, [.. starved.Concat(noPlate).Distinct(StringComparer.Ordinal)]);
        return countsWorks ? observation with { Works = ObserveWorks(system), IdleWorkDevices = IdleWorkDevices(system) } : observation;
    }

    /// <summary>記録にあるワークを、数えるための形にする。</summary>
    private static WorkObservation[] ObserveWorks(FlowHubSystem system) =>
        [.. system.WorkLedger.Works().Select(work => work switch
        {
            { Location: OnDevice { Device: var device, Phase: DeviceWorkPhase.Finished } } => new WorkObservation(work.Id.Value, work.EnteredAt, WorkSpot.FinishedOnDevice, device.Value),
            { Location: OnDevice { Device: var device } } => new WorkObservation(work.Id.Value, work.EnteredAt, WorkSpot.Other, device.Value),
            // すべての工程を終えてローダーにいるのは、出庫したワーク（人が取り出すのを待っている）
            { Location: OnLoader, Stage: WorkDesignated { CompletedSteps: var done, Recipe.Steps.Count: var total } } when done >= total =>
                new WorkObservation(work.Id.Value, work.EnteredAt, WorkSpot.Shipped, null),
            _ => new WorkObservation(work.Id.Value, work.EnteredAt, WorkSpot.Other, null),
        })];

    /// <summary>ワークを待っている装置：ワークを扱う装置で、装置の上にワークがなく、向かっているワーク（予約）もない。</summary>
    private static string[] IdleWorkDevices(FlowHubSystem system)
    {
        var busy = system.WorkLedger.Works().Select(w => w.Location).OfType<OnDevice>().Select(l => l.Device)
            .Concat(system.WorkLedger.Reservations().Select(r => r.Acceptor).OfType<DeviceAcceptor>().Select(a => a.SerialNumber))
            .ToHashSet();
        return [.. system.WorkSettings.DeviceSettings().Select(s => s.Device).Where(device => !busy.Contains(device)).Select(device => device.Value).Order(StringComparer.Ordinal)];
    }
}
