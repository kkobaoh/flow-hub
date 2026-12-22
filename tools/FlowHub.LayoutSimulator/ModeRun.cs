using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using FlowHub.AgvSimulator;
using FlowHub.Api.Composition;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Simulator;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace FlowHub.LayoutSimulator;

/// <summary>ワークの搬送のモード（スタンダードかコネクテッド）で、1回流した結果。</summary>
/// <param name="Name">案の名前。</param>
/// <param name="Mode">流したモード。</param>
internal abstract record ModeOutcome(string Name, HostLinkMode Mode);

/// <summary>システムがエラーのログを出したか、シナリオがもとの構成と合わないので、流すのをやめた。数字は出さない。</summary>
internal sealed record ModeFailed(string Name, HostLinkMode Mode, TimeSpan Simulated, string Reason) : ModeOutcome(Name, Mode);

/// <summary>最後まで流した結果。</summary>
/// <param name="Simulated">流した時間（仮の時刻で）。</param>
/// <param name="WorksEntered">入庫したワークの数（ならしの時間も含む）。</param>
/// <param name="Report">数えた結果（ならしの時間を除く）。</param>
/// <param name="FirstRefusal">上位の役の頼みを、システムが断ったときの、最初の1件（なければ、空）。</param>
internal sealed record ModeSummary(string Name, HostLinkMode Mode, TimeSpan Simulated, int WorksEntered, ModeReport Report, string FirstRefusal) : ModeOutcome(Name, Mode);

/// <summary>
/// シナリオを、ワークの搬送のモード（スタンダードかコネクテッド）で、早送りで流す。本物と同じシステムを、設定の HostLink:WorkMode と仮の上位（Simulator:UseHost）で組み立て、
/// 上位の役（<see cref="HostRole"/>）が決めた頼みを、仮の上位の口から出す。ワークの装置とローダーは、シミュレーションの中のもの（<see cref="WorkFloor"/>）に差し替える
/// （どのモードでも同じに動かし、持てる数を守らせ、上位の役にも知らせを聞かせるため）。消耗品は流さない。
/// </summary>
/// <remarks>
/// 流し方は <see cref="SimulationRun"/> と同じ（次に何かが起きる時刻まで、時刻を飛ばす）。上位への報告は裏のスレッドが送るので、時刻を進める前に、
/// 裏の処理（タイマーの処理、イベントを届けること、報告）を終えるまで待つ（<see cref="EventDeliveryWatch"/>）。同じシナリオ・同じ種は、同じ結果になる。
/// </remarks>
internal static partial class ModeRun
{
    /// <summary>流し始める仮の時刻（いつも同じにして、結果を再現できるようにする）。</summary>
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <exception cref="ArgumentException">モードが、スタンダードでもコネクテッドでもないとき。シナリオに works がないか、demand があるとき。</exception>
    public static async Task<ModeOutcome> RunAsync(Scenario scenario, HostLinkMode mode, HostRoleSettings host, ILoggerFactory loggers, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(loggers);
        scenario.Validate();
        if (mode is not (HostLinkMode.Standard or HostLinkMode.Connected))
        {
            throw new ArgumentException($"モードを比べるシミュレーションで流せるのは、スタンダードとコネクテッドです（{mode}）。", nameof(mode));
        }

        if (scenario.Works is not { } works || scenario.Demand is not null || works.Designations.Count != 1)
        {
            throw new ArgumentException($"{scenario.Name}：モードを比べるシミュレーションのシナリオには、ワークの動き（works。designations は1つだけ）を書き、消耗品の需要（demand）は書きません。");
        }

        var watch = new ErrorWatch();
        using var watching = new WatchingLoggerFactory(loggers, watch);
        var clock = new VirtualClock(Start);
        var directory = Directory.CreateTempSubdirectory("flowhub-layout-simulator-").FullName;
        try
        {
            var initialData = scenario.InitialData;
            if (scenario.Stations is not AllStations)
            {
                initialData = Path.Combine(directory, "initial-data.json");
                await File.WriteAllTextAsync(initialData, BaseConfiguration.WithStations(scenario.InitialData, scenario.Stations), cancellationToken).ConfigureAwait(false);
            }

            // 本番と同じ読み方で、設定を作る（モードと、仮の上位）
            var configuration = new ConfigurationManager();
            configuration["Database:Provider"] = "Sqlite";
            configuration["Database:SqliteDirectory"] = directory;
            configuration["Identity:SetupPassword"] = "layout-simulator-only"; // 画面は使わないが、起動の確かめを通すため
            configuration["System:StartOnLaunch"] = "true";
            configuration["InitialData:Path"] = initialData;
            configuration["Simulator:UseHost"] = "true";
            configuration["HostLink:WorkMode"] = mode.ToString();
            var settings = FlowHubSettings.Read(configuration, directory);

            var gateway = new FloorGateway();
            ExternalPartnerTargets? targets = null;
            // 判断の知らせの購読と、届け終えたかの見張りは、起動の口で登録しておき、処理はあとでつなぐ（登録は起動のときだけ。2026-12-21）
            var prepositions = new EventTap<HostPrepositionChanged>();
            var heldBack = new EventTap<HostTransportHeldBack>();
            var released = new EventTap<HostTransportReleased>();
            var deliveries = new EventDeliveryWatch();
            using var system = await FlowHubSystem.StartAsync(
                settings,
                () => new FloorPartners(SimulatedPartners.Create(settings.Simulator, clock, watching, mode), gateway, attached => targets = attached),
                clock,
                watching,
                subscriptions =>
                {
                    prepositions.Subscribe(subscriptions);
                    heldBack.Subscribe(subscriptions);
                    released.Subscribe(subscriptions);
                    deliveries.Subscribe(subscriptions);
                },
                cancellationToken).ConfigureAwait(false);
            deliveries.Attach(system);
            var linked = system.WorkHostLink as WorkHostLinkPart.Linked ?? throw new InvalidOperationException("上位との連携を組み込めていません。");
            var simulatedHost = linked.SimulatedHost;

            var devices = system.WorkSettings.DeviceSettings().ToDictionary(s => s.Device.Value, s => s.Capacity, StringComparer.Ordinal);
            var metrics = new ModeMetrics(Start, Start + TimeSpan.FromMinutes(scenario.WarmUpMinutes), devices.Keys);
            var role = new HostRole(host, RecipeSteps(system.WorkSettings, works.Designations[0].Recipe));
            var floor = new WorkFloor(new FloorSettings(settings.Simulator.DeviceTransferDelay, works, scenario.Seed, devices, EntryLoaders(system.WorkSettings, works)), role, metrics, Start);
            floor.Connect(new Links(targets ?? throw new InvalidOperationException("装置とローダーの知らせる先が、つながっていません。"), simulatedHost, cancellationToken));
            gateway.Floor = floor;

            // コネクテッドの判断の知らせ（裏のスレッドからも届くので、ためておいて、流す側のスレッドで数える）
            var heard = new ConcurrentQueue<Action>();
            prepositions.On(e => Hear(heard, clock, e, metrics));
            heldBack.On(e =>
            {
                var at = clock.GetUtcNow();
                heard.Enqueue(() => metrics.HeldBack(e.Command.Value, at));
            });
            released.On(e =>
            {
                var at = clock.GetUtcNow();
                heard.Enqueue(() => metrics.Released(e.Command.Value, at, e.Basis == HostReleaseBasis.HoldLimitPassed));
            });

            var chargePanels = BaseConfiguration.ChargePanels(scenario.InitialData);
            var motion = scenario.Agv with { ChargePanels = chargePanels };
            var link = new AgvLink(system.Traffic);
            var agvs = new List<AgvBridge>();
            foreach (var placement in scenario.Agvs)
            {
                var id = new AgvSerialNumber(placement.SerialNumber);
                await system.Dispatching.ChangeControlStatusAsync(
                    id, ControlStatus.Auto, PositionReset.To(new PanelId(placement.Panel), new Heading(placement.Heading)), cancellationToken).ConfigureAwait(false);
                agvs.Add(new AgvBridge(id, link, new SimulatedAgv(motion, clock.GetUtcNow()), system.AfterWorkAsync));
            }

            var placed = scenario.Agvs.Select(a => new AgvSerialNumber(a.SerialNumber)).ToHashSet();
            var end = Start + TimeSpan.FromMinutes(scenario.WarmUpMinutes + scenario.MeasureMinutes);
            var firstRefusal = "";
            while (true)
            {
                // 今の時刻のまま、やり取りが落ち着くまで回す（何も起きない回が、2回続くまで）
                for (var quiet = 0; quiet < 2;)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var sent = simulatedHost.Attempts;
                    await WhenBackgroundIdleAsync(system, linked, deliveries, cancellationToken).ConfigureAwait(false);
                    var now = clock.GetUtcNow();
                    var changed = false;
                    foreach (var agv in agvs)
                    {
                        changed |= await agv.TakeCommandsAsync(now, cancellationToken).ConfigureAwait(false);
                        changed |= await agv.AdvanceAsync(now, cancellationToken).ConfigureAwait(false);
                    }

                    changed |= await floor.StepAsync(now, cancellationToken).ConfigureAwait(false);
                    foreach (var order in role.Take(now))
                    {
                        changed = true;
                        var request = new HostWorkTransportRequest(new HostCommandId(order.Command), new WorkId(order.Work), Acceptor(order.Destination)) { Source = HostRequestedSource.At(Acceptor(order.Source)) };
                        if (await simulatedHost.RequestTransportAsync(request, cancellationToken).ConfigureAwait(false) is HostRequestRefused refused)
                        {
                            metrics.Refused(now);
                            firstRefusal = firstRefusal.Length > 0 ? firstRefusal : $"{order.Command}（{order.Work} を {order.Source} から {order.Destination} へ）：{refused.Reason}";
                        }
                    }

                    quiet = changed || simulatedHost.Attempts != sent ? 0 : quiet + 1;
                }

                if (watch.First is LoggedFailure failure)
                {
                    return new ModeFailed(scenario.Name, mode, clock.GetUtcNow() - Start, failure.Reason);
                }

                while (heard.TryDequeue(out var count))
                {
                    count();
                }

                metrics.Observe(clock.GetUtcNow(), Observe(system, placed));
                if (clock.GetUtcNow() >= end)
                {
                    break;
                }

                var next = agvs.Select(a => a.NextDue).Append(clock.NextDue).Append(floor.NextDue(clock.GetUtcNow())).Append(role.NextDue(clock.GetUtcNow())).Where(due => due is not null).Min() ?? end;
                var target = next < end ? next : end;
                clock.AdvanceTo(target > clock.GetUtcNow() ? target : clock.GetUtcNow());
                await system.WhenSimulatorIdleAsync().ConfigureAwait(false);
                foreach (var agv in agvs)
                {
                    await agv.AdvanceAsync(clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                }
            }

            return new ModeSummary(scenario.Name, mode, clock.GetUtcNow() - Start, floor.Entered, metrics.Finish(clock.GetUtcNow()), firstRefusal);
        }
        catch (ScenarioMismatchException mismatch)
        {
            return new ModeFailed(scenario.Name, mode, clock.GetUtcNow() - Start, mismatch.Message);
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

    /// <summary>裏で進む処理（仮の相手の知らせ、タイマーの処理、先回りの見直し、イベントを届けること、上位への報告）を、終えるまで待つ。</summary>
    private static async Task WhenBackgroundIdleAsync(FlowHubSystem system, WorkHostLinkPart.Linked linked, EventDeliveryWatch deliveries, CancellationToken cancellationToken)
    {
        await system.WhenSimulatorIdleAsync().ConfigureAwait(false);
        await system.Traffic.WhenTimersIdleAsync().ConfigureAwait(false);
        await system.Dispatching.WhenTimersIdleAsync().ConfigureAwait(false);
        await linked.WhenPrepositionIdleAsync().ConfigureAwait(false);
        await deliveries.WhenDeliveredAsync(cancellationToken).ConfigureAwait(false);
        await linked.WhenReportsIdleAsync().ConfigureAwait(false);
    }

    /// <summary>上位の役が使う、レシピの工程ごとの装置。</summary>
    /// <exception cref="ScenarioMismatchException">もとの構成に、そのレシピがないとき。</exception>
    private static string[][] RecipeSteps(IWorkSettings settings, string recipe) =>
        settings.Recipes().FirstOrDefault(r => r.Id.Value == recipe) is { } found
            ? [.. found.Steps.Select(step => step.Devices.Select(d => d.Device.Value).ToArray())]
            : throw new ScenarioMismatchException($"works.designations：もとの構成にないレシピです（{recipe}）。");

    /// <summary>入庫するローダーと、置ける数。</summary>
    /// <exception cref="ScenarioMismatchException">入庫するローダーに、ワークの設定がないとき。</exception>
    private static Dictionary<string, int> EntryLoaders(IWorkSettings settings, WorkDemandSettings works)
    {
        var configured = settings.Loaders()
            .Where(l => l.Setting is LoaderConfigured)
            .ToDictionary(l => l.Registration.SerialNumber.Value, l => ((LoaderConfigured)l.Setting).Setting.Capacity, StringComparer.Ordinal);
        return (works.Loaders ?? [.. configured.Keys]).ToDictionary(
            name => name,
            name => configured.TryGetValue(name, out var capacity) ? capacity : throw new ScenarioMismatchException($"works.loaders：ワークの設定のあるローダーではありません（{name}）。"),
            StringComparer.Ordinal);
    }

    private static WorkAcceptor Acceptor(HostSpot spot) => spot switch
    {
        HostSpot.Device { SerialNumber: var device } => WorkAcceptor.Device(new DeviceSerialNumber(device)),
        HostSpot.Loader { SerialNumber: var loader } => WorkAcceptor.Loader(new LoaderSerialNumber(loader)),
        _ => throw new InvalidOperationException($"想定していない搬送元・搬送先です（{spot}）。"),
    };

    /// <summary>先回りの判断の知らせを、数える側へ伝える（寄せた、終えた。終えたわけは、知らせの文の終わりの「（わけ）」から読む）。</summary>
    private static void Hear(ConcurrentQueue<Action> heard, VirtualClock clock, HostPrepositionChanged changed, ModeMetrics metrics)
    {
        var at = clock.GetUtcNow();
        switch (changed.Step)
        {
            case HostPrepositionStep.Approaching:
                heard.Enqueue(() => metrics.Prepositioned(at));
                break;
            case HostPrepositionStep.Ended:
                var reason = EndReason().Match(changed.Detail) is { Success: true } match ? match.Groups[1].Value : "";
                heard.Enqueue(() => metrics.PrepositionEnded(at, reason));
                break;
            case HostPrepositionStep.Planned:
            case HostPrepositionStep.NotPlanned:
            case HostPrepositionStep.Waiting:
                break;
            default:
                throw new InvalidOperationException($"想定していない先回りの段階です（{changed.Step}）。");
        }
    }

    [GeneratedRegex(@"（([A-Za-z]+)）$")]
    private static partial Regex EndReason();

    /// <summary>今の AGV の様子を、数えるための形にする。</summary>
    private static AgvSample[] Observe(FlowHubSystem system, HashSet<AgvSerialNumber> placed)
    {
        var assigned = system.Dispatching.ListTransports().Select(t => t.Progress).OfType<AssignedTo>().ToArray();
        var stages = assigned.GroupBy(a => a.Agv).ToDictionary(g => g.Key, g => g.First().Stage);
        return [.. system.Traffic.ListAgvs().Where(view => placed.Contains(view.Id)).OrderBy(view => view.Id.Value, StringComparer.Ordinal).Select(view =>
        {
            var stage = stages.TryGetValue(view.Id, out var found) ? found : (AssignedTransportStage?)null;
            var loaded = stage is AssignedTransportStage.RaisingAtSource or AssignedTransportStage.MovingToDestination
                or AssignedTransportStage.LoweringAtDestination or AssignedTransportStage.TransferringAtDestination || system.Dispatching.IsLoaded(view.Id);
            var stopped = view.State == AgvState.Idle && !view.CarrierMoving;
            var hold = stage switch
            {
                AssignedTransportStage.TransferringAtSource => AgvHold.TransferAtSource,
                AssignedTransportStage.TransferringAtDestination => AgvHold.TransferAtDestination,
                _ => stopped && view.Waiting is not NotWaiting ? AgvHold.Reservation : AgvHold.None,
            };
            return new AgvSample(view.Id.Value, view.CumulativeDistanceMm, loaded, hold);
        })];
    }

    /// <summary>シミュレーションの中の装置とローダーの知らせを、システム（受け渡しの窓口、装置とローダーの知らせの口）と、仮の上位へ渡す。</summary>
    private sealed class Links(ExternalPartnerTargets targets, HostSimulator host, CancellationToken stopping) : IFloorLinks
    {
        public async Task TransferCompletedAsync(TransportId transport, TransferSide side, string work, CancellationToken cancellationToken)
        {
            await targets.Transfers.ReportTransferCompletedAsync(transport, side, new WorkTransferred(new WorkId(work)), cancellationToken).ConfigureAwait(false);
            await targets.AfterWork(stopping).ConfigureAwait(false);
        }

        public async Task DeviceAcceptingAsync(string device, CancellationToken cancellationToken)
        {
            await targets.WorkSignals.ReportDeviceAcceptingAsync(new DeviceSerialNumber(device), cancellationToken).ConfigureAwait(false);
            await targets.AfterWork(stopping).ConfigureAwait(false);
        }

        public async Task ProcessingFinishedAsync(string device, string work, CancellationToken cancellationToken)
        {
            await targets.WorkSignals.ReportProcessingFinishedAsync(new DeviceSerialNumber(device), new WorkId(work), cancellationToken).ConfigureAwait(false);
            await targets.AfterWork(stopping).ConfigureAwait(false);
        }

        public async Task EnteredAsync(string loader, string work, CancellationToken cancellationToken)
        {
            await targets.WorkSignals.ReportEnteredAsync(new LoaderSerialNumber(loader), ReadWorkId.Of(new WorkId(work)), cancellationToken).ConfigureAwait(false);
            await targets.AfterWork(stopping).ConfigureAwait(false);
        }

        public async Task TakenOutAsync(string loader, string work, CancellationToken cancellationToken)
        {
            // ローダーの知らせ（取り出された、出庫を受け入れできる）と、上位の「外へ出た」の知らせ（記録から外すのは、上位の知らせ）
            await targets.WorkSignals.ReportTakenOutAsync(new LoaderSerialNumber(loader), new WorkId(work), cancellationToken).ConfigureAwait(false);
            await targets.WorkSignals.ReportLoaderAcceptingAsync(new LoaderSerialNumber(loader), cancellationToken).ConfigureAwait(false);
            await targets.AfterWork(stopping).ConfigureAwait(false);
            await host.ReportTakenOutAsync(new WorkId(work), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>ワークの受け渡しの許可を、シミュレーションの中の装置とローダーへ渡す。</summary>
    private sealed class FloorGateway : ITransferGateway
    {
        /// <summary>渡す先（システムを組み立てたあとに作るので、あとから決める）。</summary>
        public WorkFloor? Floor { get; set; }

        public Task GrantTransferAsync(TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken)
        {
            var floor = Floor ?? throw new InvalidOperationException("シミュレーションの中の装置とローダーを、まだ作っていません。");
            var work = contents is WorkTransferContents { Work: var id } ? id.Value : throw new ArgumentException($"ワークの受け渡しではありません（{contents}）。", nameof(contents));
            floor.Grant(
                partner switch
                {
                    DeviceTransferPartner { SerialNumber: var device } => new HostSpot.Device(device.Value),
                    LoaderTransferPartner { SerialNumber: var loader } => new HostSpot.Loader(loader.Value),
                    _ => throw new ArgumentException($"ワークを受け渡す相手ではありません（{partner}）。", nameof(partner)),
                },
                transport,
                side,
                work);
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// 外の相手の組：ワークの受け渡しだけを、シミュレーションの中の装置とローダーへ渡し、ほか（消耗品の装置・ステーション・上位、起動したときの知らせ）は、本番の仮の相手の組のまま。
    /// </summary>
    private sealed class FloorPartners(SimulatedPartners inner, FloorGateway floor, Action<ExternalPartnerTargets> attached) : IExternalPartners
    {
        public ITransferGateway Transfers { get; } = new Router(inner.Transfers, floor);

        public IStationGateway Stations => inner.Stations;

        public IUpstreamGateway Upstream => inner.Upstream;

        public IWorkProcessingGateway WorkProcessing => inner.WorkProcessing;

        public void Attach(ExternalPartnerTargets targets)
        {
            inner.Attach(targets);
            attached(targets);
        }

        public Task StartAsync(CancellationToken cancellationToken) => inner.StartAsync(cancellationToken);

        public Task WhenIdleAsync() => inner.WhenIdleAsync();

        public Task NoticeEmptyPlatesShortAsync(StationSerialNumber station, PlateTypeId plateType) => inner.NoticeEmptyPlatesShortAsync(station, plateType);

        public void Dispose() => inner.Dispose();

        private sealed class Router(ITransferGateway others, FloorGateway works) : ITransferGateway
        {
            public Task GrantTransferAsync(TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken) =>
                (contents is WorkTransferContents ? works : others).GrantTransferAsync(partner, transport, side, contents, cancellationToken);
        }
    }
}
