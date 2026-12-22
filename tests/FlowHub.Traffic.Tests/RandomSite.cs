using System.Globalization;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// ランダムなマップの現場：現物の AGV（<see cref="FieldAgv"/>）と、本物の交通整理を、窓口（<see cref="AgvLink"/>）だけでつなぐ。
/// 1手ごとに、起きることを種で選ぶ。同じ種なら、いつも同じことが起きる。
/// </summary>
/// <remarks>
/// 起きること：AGV が進む、コマンドを取りに来る（応答が失われることもある）、通知が届く（重なる、入れ替わることもある）、行き先を頼む、取りやめる、
/// 緊急停止、AGV のエラー、AGV の再起動、サーバーの再起動、時間がたつ、人が直す（アラームクリア、位置リセット）、
/// AGV が本当の位置を見失う（十字を通り過ぎる、違うパネルに着く）、マップの差し替え、コントロールステータスの切り替え（切り離して運び出す、戻すのも）、マニュアルで動かす、キャリアの上げ下げ、どかす動きを止める。
/// 1手ごとに、現物の AGV が使っているパネルを、その AGV が予約していることを確かめる（<see cref="Verify"/>）。
/// 見失った AGV だけは、人が位置リセットするまで予約の外にいる（防ぎようがない）。代わりに、直すまで走り出さないことを確かめる。
/// </remarks>
internal sealed class RandomSite : IDisposable
{
    private static readonly CancellationToken None = CancellationToken.None;

    private RandomMap _map;
    private MapSnapshot _published;
    private readonly IMapEditor _store;
    private readonly Random _random;
    private readonly FakeTimeProvider _clock = TrafficFactory.Clock();
    private readonly TrafficPlanningOptions _options;
    private readonly InMemoryCommandNumberStore _numbers = new();
    private readonly InMemoryAgvTravelStore _travels = new();
    private readonly InMemoryControlStatusStore _controls = new();
    private readonly List<FieldAgv> _agvs = [];
    private readonly RecordingPublisher _events = new();
    private readonly HashSet<AgvSerialNumber> _specialAgvs = [];
    private readonly List<string> _log = [];
    private TrafficService _traffic;
    private AgvLink _link;

    private RandomSite(int seed)
    {
        _map = RandomMap.Create(seed);
        _random = new Random(seed);
        _published = SnapshotOf(_map);
        _store = InMemoryMap.Create();
        _store.Publish(_published);

        // 改善の時間は、時計を手で進めるまで減らないので、よくならなくなるまで改善する（ありと、なしを混ぜる）
        _options = new TrafficPlanningOptions { ImprovementBudget = _random.Next(2) == 0 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(200) };
        _traffic = StartServer();
        _link = new AgvLink(_traffic);
    }

    /// <summary>起きたことの数（確かめたいことが、ちゃんと起きているかを見るため）。</summary>
    public Dictionary<string, int> Counts { get; } = [];

    /// <summary>現場を作り、AGV を置いて、位置リセットを頼むところまで。</summary>
    public static async Task<RandomSite> CreateAsync(int seed)
    {
        var site = new RandomSite(seed);
        string[] panels = [.. site._map.Panels.Select(p => p.Id)];
        site._random.Shuffle(panels);
        var router = new ExhaustiveRouter(site._map, 500, 250, 90);
        foreach (var (index, panel) in panels.Take(site._random.Next(1, Math.Clamp(panels.Length / 2, 1, 6) + 1)).Index())
        {
            var agv = new FieldAgv(new AgvSerialNumber($"AG{index + 1:D4}"), panel, site.HeadingAt(panel), router, site.Require);
            site._agvs.Add(agv);
            if (site._random.Next(2) == 0)
            {
                site._specialAgvs.Add(agv.Id);
            }

            site.Register(agv.Id);
            Assert.True(await site._traffic.ResetPositionAsync(agv.Id, new KnownAgvPosition(new(agv.Panel), new(agv.Heading)), None));
        }

        return site;
    }

    /// <summary>乱れのある中で、何手か進める。</summary>
    public async Task RunAsync(int moves)
    {
        for (var count = 0; count < moves; count++)
        {
            await StepAsync(_agvs[_random.Next(_agvs.Count)]);
            Verify();
        }
    }

    /// <summary>
    /// 乱れを止めて、人がすべて直し、全台に新しい行き先を1つずつ頼み、動くものがなくなるまで進める。
    /// 着いていない AGV は、塞がれていて行けないと、わけがわかっていることを確かめる（だまって止まらない。基本の原則5）。
    /// </summary>
    public async Task SettleAsync()
    {
        await _traffic.SetEvacuationEnabledAsync(true, None);
        await RunQuietlyAsync();
        foreach (var agv in _agvs)
        {
            var view = _traffic.GetAgv(agv.Id);
            Require(
                view is { State: AgvState.Idle, Control: ControlStatus.Auto, CarrierRaised: true } && agv is { HasWork: false, Carrier: FieldCarrier.Up },
                $"人が直したのに、{agv.Id} が、オートで、キャリアが上がった待機中に戻りません（{view.Control}、{view.State}）。");
        }

        string[] panels = [.. _map.Panels.Select(p => p.Id)];
        _random.Shuffle(panels);
        foreach (var (agv, panel) in _agvs.Zip(panels))
        {
            await MoveAsync(agv, panel);
        }

        await RunQuietlyAsync();
        foreach (var agv in _agvs)
        {
            var view = _traffic.GetAgv(agv.Id);
            Require(view.Position == AgvPosition.At(new(agv.Panel), new(agv.Heading)), $"{agv.Id} の位置の覚え（{view.Position}）が、現物と違います。");
            if (_traffic.DestinationOf(agv.Id) is not { } destination)
            {
                Count("落ち着いてから、着いた");
                continue;
            }

            Count("落ち着いてから、塞がれている");
            var told = _events.Of<EscapeImpossible>().LastOrDefault()?.Agvs.Contains(agv.Id) ?? false; // 待ちの輪を解けないと、人に知らせた
            Require(view.Waiting is BlockedByOthers || told, $"{agv.Id} が、{destination} へ着かないまま、だまって止まりました（{view.State}、{view.Waiting}、経路 {string.Join("、", view.RoutePanels)}、マップの上では {_traffic.EstimateMoveCost(agv.Id, destination)}）。");
        }
    }

    public void Dispose() => _traffic.Dispose();

    /// <summary>失敗の文に出す、マップと、起きたことのすべて。</summary>
    public override string ToString() => string.Join(
        Environment.NewLine,
        ["AGV：", .. _agvs.Select(a => $"  {a}、予約 {string.Join("、", _traffic.GetAgv(a.Id).ReservedPanels)}、{_traffic.GetAgv(a.Id).Control}、{_traffic.GetAgv(a.Id).State}"), "起きたこと：", .. _log.Select(l => $"  {l}"), $"{_map}"]);

    private async Task StepAsync(FieldAgv agv)
    {
        switch (_random.Next(1000))
        {
            case < 330:
                agv.Progress();
                break;
            case < 540:
                await PollAsync(agv, lost: _random.Next(10) == 0);
                break;
            case < 770:
                await DeliverAsync(agv, _random.Next(100));
                break;
            case < 800:
                await ChangeCarrierAsync(agv);
                break;
            case < 820:
                await ChangeControlAsync(agv);
                break;
            case < 880 when _traffic.GetAgv(agv.Id).Control == ControlStatus.Manual:
                await DriveManuallyAsync(agv);
                break;
            case < 880 when _traffic.DestinationOf(agv.Id) is null && !agv.Rebooted:
                await MoveAsync(agv, ChooseDestination());
                break;
            case >= 880 and < 895 when _traffic.GetAgv(agv.Id).Control is ControlStatus.Auto or ControlStatus.AssignmentPaused:
                Log($"{agv.Id} を取りやめる");
                await _traffic.StopAgvAsync(agv.Id, "stop", None);
                break;
            case >= 895 and < 905 when _traffic.GetAgv(agv.Id).Control != ControlStatus.Detached:
                Log($"{agv.Id} を緊急停止");
                await _traffic.EmergencyStopAsync(agv.Id, None);
                break;
            case >= 905 and < 913 when !agv.Alarm && !agv.Rebooted:
                Log($"{agv.Id} のバンパーが押された");
                agv.Fail(AgvReportedError.BumperPressed);
                break;
            case >= 913 and < 917 when !agv.Alarm && !agv.Rebooted:
                Log($"{agv.Id} が十字を見落とした");
                agv.Fail(AgvReportedError.CrossMissed);
                break;
            case >= 917 and < 922:
                Log($"{agv.Id} を再起動");
                agv.Reboot();
                break;
            case >= 922 and < 962:
                await RepairAsync(agv);
                break;
            case >= 962 and < 965:
                await ReplaceMapAsync();
                break;
            case >= 965 and < 974 when FindMoving() is { } moving:
                LosePosition(moving, moving.MovingTo[0]);
                break;
            case >= 965 and < 990:
                await WaitAsync(TimeSpan.FromSeconds(_random.Next(1, 21)));
                break;
            case >= 990 and < 994:
                await _traffic.SetHasTransportAsync(agv.Id, _random.Next(2) == 0, None);
                break;
            case >= 997 and < 999:
                await _traffic.SetEvacuationEnabledAsync(_random.Next(3) != 0, None);
                break;
            case >= 994 and < 997:
                RestartServer();
                break;
            default:
                break;
        }
    }

    /// <summary>乱れなしで、動くものがなくなるまで進める。待ちの輪や長い停止のタイマーが働くだけの時間も待つ。</summary>
    private async Task RunQuietlyAsync()
    {
        const int EnoughSeconds = 90;
        const int Limit = 3000;
        var still = 0;
        for (var round = 0; still < EnoughSeconds; round++)
        {
            Require(round < Limit, "いつまでも落ち着きません。");
            var before = string.Join("、", _agvs);
            foreach (var agv in _agvs)
            {
                await RepairAsync(agv);
                await ReturnToAutoAsync(agv);
                await PollAsync(agv, lost: false);
                agv.Progress();
                Verify();
                while (agv.Outgoing.Count > 0)
                {
                    await DeliverAsync(agv, trouble: 99);
                    Verify();
                }
            }

            await WaitAsync(TimeSpan.FromSeconds(1));
            still = before == string.Join("、", _agvs) ? still + 1 : 0;
        }
    }

    /// <summary>コマンドを取りに来る。応答が失われたら、AGV は受け取っていないので、同じ番号でまた取りに来る。</summary>
    /// <remarks>
    /// 見失った AGV は、そのエラーが届いてから取りに来る。エラーがまだ届いていないと、前の停止へのアラームクリアを渡してしまい、AGV が続きを走り出す
    /// （サーバーは、まだエラーを知らないので防げない。docs/open-issues.md「見失ったことを知らせる前のアラームクリア」）。
    /// </remarks>
    private async Task PollAsync(FieldAgv agv, bool lost)
    {
        while (agv.Lost && agv.Outgoing.Count > 0)
        {
            await DeliverAsync(agv, trouble: 99);
        }

        var commands = await _link.TakeCommandsAsync(agv.Id, agv.LastReceived, None);
        if (commands.Count == 0)
        {
            return;
        }

        Log($"{agv.Id}（受信 {agv.LastReceived}）に渡す{(lost ? "が、失われた" : "")}：{string.Join(" / ", commands.Select(c => c is AgvMotionCommand m ? $"{m.Number} {string.Join("、", m.Steps)}" : $"{c}"))}");
        if (lost)
        {
            Count("応答が失われた");
            return;
        }

        agv.Receive(commands);
    }

    /// <summary>通知を1つ届ける。</summary>
    /// <param name="trouble">10 未満なら届いたあとに送り直す（重なる）。10〜12 なら、あとの通知が先に届く。</param>
    private async Task DeliverAsync(FieldAgv agv, int trouble)
    {
        if (agv.Outgoing.Count == 0)
        {
            return;
        }

        var index = trouble is >= 10 and < 13 && agv.Outgoing.Count > 1 ? 1 : 0;
        var report = agv.Outgoing[index];
        Log($"{agv.Id} から届く{(index > 0 ? "（入れ替わり）" : "")}：{report}");
        Count(index > 0 ? "通知が入れ替わった" : "通知が届いた");
        await _link.ReportAsync(agv.Id, report, None);
        if (trouble < 10)
        {
            Count("通知が重なった");
            await _link.ReportAsync(agv.Id, report, None);
        }

        agv.Outgoing.RemoveAt(index);
    }

    /// <summary>行き先。半分ほどは、キャリアを上げ下げできる受け渡しパネル（あれば）。</summary>
    private string ChooseDestination()
    {
        PanelId[] transfers = [.. _published.Panels.Where(p => p.Type is PanelType.Transfer or PanelType.SpecialTransfer).Select(p => p.Id)];
        return transfers.Length > 0 && _random.Next(2) == 0
            ? transfers[_random.Next(transfers.Length)].Value
            : _map.Panels[_random.Next(_map.Panels.Count)].Id;
    }

    private async Task MoveAsync(FieldAgv agv, string destination)
    {
        var due = _random.Next(3) == 0 ? MoveDeadline.None : MoveDeadline.At(_clock.GetUtcNow().AddSeconds(_random.Next(300)));
        var result = await _traffic.MoveAgvAsync(agv.Id, new(destination), due, "move", None);
        Log($"{agv.Id} を {destination} へ：{result}");
        Count($"頼み：{result}");
    }

    /// <summary>
    /// 人が現物を見て直す。異常で止まっているか、再起動した AGV なら、十字の上へ動かして位置リセット（走行中や、キャリアの上げ下げ中と見えている間は、システムが断る）。緊急停止中なら、アラームクリア。
    /// </summary>
    private async Task RepairAsync(FieldAgv agv)
    {
        var view = _traffic.GetAgv(agv.Id);
        var state = view.State;
        if (view.Control == ControlStatus.Detached)
        {
            return; // 戻すとき（ステータスの切り替え）に、位置を指定する
        }

        if (state != AgvState.Moving && !(state == AgvState.Idle && view.CarrierMoving) && (agv.Rebooted || (state == AgvState.Error && (agv.Alarm || !agv.HasWork))))
        {
            if (WhereToReset(agv) is not { } panel)
            {
                return; // 置けるパネルが空くまで待つ
            }

            var heading = EntryOr(panel, agv.Heading);
            agv.PushByHand(panel, heading);
            Log($"{agv.Id} を {agv.Panel}（{heading}度）に位置リセット");
            Count("位置リセット");
            Require(await _traffic.ResetPositionAsync(agv.Id, new KnownAgvPosition(new(agv.Panel), new(heading)), None), $"{agv.Id} が今いる {agv.Panel} への位置リセットが、断られました。");
        }
        else if (state == AgvState.EmergencyStopped && view.Control != ControlStatus.Locked)
        {
            Log($"{agv.Id} をアラームクリア");
            Count("アラームクリア");
            await _traffic.ClearAlarmAsync(agv.Id, None);
        }
    }

    /// <summary>システムが受け付けるときだけ、キャリアを上げるか下げる（受け渡しパネルで、待機中のとき）。</summary>
    private async Task ChangeCarrierAsync(FieldAgv agv)
    {
        var view = _traffic.GetAgv(agv.Id);
        if (view.State != AgvState.Idle || view.CarrierMoving || view.Control is ControlStatus.Locked or ControlStatus.Detached)
        {
            return;
        }

        var manual = view.Control == ControlStatus.Manual;
        if (!view.CarrierRaised)
        {
            Log($"{agv.Id} のキャリアを上げる");
            Count("キャリアを上げる");
            await (manual ? _traffic.ManualRaiseCarrierAsync(agv.Id, None) : _traffic.RaiseCarrierAsync(agv.Id, "raise", None));
        }
        else if (view.Position is KnownAgvPosition { Panel: var panel, Heading: var heading }
            && _published.Panels.Single(p => p.Id == panel) is var here
            && (here.Type == PanelType.Transfer || here.CarrierLoweringHeading == LoweringHeading.At(heading)))
        {
            Log($"{agv.Id} のキャリアを下げる");
            Count("キャリアを下げる");
            await (manual ? _traffic.ManualLowerCarrierAsync(agv.Id, None) : _traffic.LowerCarrierAsync(agv.Id, "lower", None));
        }
    }

    /// <summary>
    /// コントロールステータスを、切り替えられるものの1つへ切り替える。切り離しは、現物が止まっているのを確かめて運び出し、戻すときは、空いているパネルへ置く。
    /// </summary>
    private async Task ChangeControlAsync(FieldAgv agv)
    {
        var view = _traffic.GetAgv(agv.Id);
        ControlStatus[] all = [ControlStatus.Auto, ControlStatus.AssignmentPaused, ControlStatus.Manual, ControlStatus.Locked];
        if (view.Control == ControlStatus.Detached)
        {
            await PutBackAsync(agv, all[_random.Next(all.Length)]);
            return;
        }

        ControlStatus[] targets =
        [
            .. all.Where(target => target is ControlStatus.Manual or ControlStatus.Locked
                ? view.State is AgvState.Idle or AgvState.EmergencyStopped
                : view.Manual == ManualActivity.None),
            .. view.Control == ControlStatus.Locked && agv.AtRest ? [ControlStatus.Detached] : Array.Empty<ControlStatus>(),
        ];
        if (targets.Length > 0)
        {
            await SwitchAsync(agv, targets[_random.Next(targets.Length)], PositionReset.None);
        }
    }

    private async Task<bool> SwitchAsync(FieldAgv agv, ControlStatus target, PositionReset position)
    {
        var accepted = await _traffic.ChangeControlStatusAsync(agv.Id, target, position, None);
        Log($"{agv.Id} を {target} へ切り替え{(position is PositionResetTo to ? $"（{to.Panel}、{to.Heading.Degrees}度に置く）" : "")}：{accepted}");
        Count($"切り替え：{target}");
        agv.ManualAllowed |= target == ControlStatus.Manual;
        if (target == ControlStatus.Detached)
        {
            agv.CarryAway();
        }

        return accepted;
    }

    /// <summary>切り離した AGV を、現物のいないパネルのどれかへ戻す。ほかの AGV が予約していて断られたら、戻さない。</summary>
    private async Task PutBackAsync(FieldAgv agv, ControlStatus target)
    {
        if (!agv.CarriedAway)
        {
            return; // もう戻した（位置リセットの完了を待っている）
        }

        var panel = _map.Panels[_random.Next(_map.Panels.Count)].Id;
        var heading = HeadingAt(panel);
        if (!_agvs.SelectMany(a => a.Occupied).Contains(panel) && await SwitchAsync(agv, target, PositionReset.To(new(panel), new(heading))))
        {
            Count("マップへ戻した");
            agv.PutBack(panel, heading);
        }
    }

    /// <summary>マニュアルで、行き先を指定するか、1つずつの動作を送る（システムが受け付ける状態のときだけ）。</summary>
    private async Task DriveManuallyAsync(FieldAgv agv)
    {
        var view = _traffic.GetAgv(agv.Id);
        if (!view.CarrierRaised || view.CarrierMoving || view.Manual == ManualActivity.Destination || view.State is not (AgvState.Idle or AgvState.Moving))
        {
            return;
        }

        if (view.State == AgvState.Idle && _random.Next(2) == 0)
        {
            var panel = _map.Panels[_random.Next(_map.Panels.Count)].Id;
            Heading? arrival = _random.Next(2) == 0 ? null : new Heading(_random.Next(4) * 90);
            var moved = await _traffic.ManualMoveAsync(agv.Id, new(panel), arrival, None);
            Log($"{agv.Id} をマニュアルで {panel}（{arrival}）へ：{moved}");
            Count($"マニュアルの行き先：{moved}");
            return;
        }

        ManualStep step = _random.Next(5) switch
        {
            0 or 1 => new ManualForward(),
            2 => new ManualBackward(),
            3 => new ManualRotate(_random.Next(4) * 90),
            _ => new ManualFreeRotate(HeadingAt(view.Position is KnownAgvPosition { Panel: var here } ? here.Value : agv.Panel)),
        };
        var stepped = await _traffic.ManualStepAsync(agv.Id, step, None);
        Log($"{agv.Id} をマニュアルで {step}：{stepped}");
        Count($"マニュアルの動作：{stepped}");
    }

    /// <summary>人が、オートに戻し、キャリアを上げる（マニュアルで走っている途中なら、走り終えてから）。</summary>
    private async Task ReturnToAutoAsync(FieldAgv agv)
    {
        var view = _traffic.GetAgv(agv.Id);
        if (view.Control == ControlStatus.Detached)
        {
            if (!agv.CarriedAway && agv.Rebooted)
            {
                // 戻す途中で再起動したので、置いたところをもう一度教える
                agv.PushByHand(agv.Panel, EntryOr(agv.Panel, agv.Heading)); // マップの差し替えで行き止まりになっていたら、入ってくる向きに直す
                await SwitchAsync(agv, ControlStatus.Auto, PositionReset.To(new(agv.Panel), new(agv.Heading)));
            }

            await PutBackAsync(agv, ControlStatus.Auto);
        }
        else if (view is { Control: ControlStatus.Manual, State: AgvState.Idle, Manual: ManualActivity.Destination })
        {
            await SwitchAsync(agv, ControlStatus.Locked, PositionReset.None); // 塞がれて待っている行き先を捨てる
        }
        else if (view.Control != ControlStatus.Auto && view.Manual == ManualActivity.None)
        {
            await SwitchAsync(agv, ControlStatus.Auto, PositionReset.None);
        }
        else if (!view.CarrierRaised)
        {
            await ChangeCarrierAsync(agv);
        }
    }

    /// <summary>隣のパネルへ動いている途中の AGV。いなければ、走る指示を持っている AGV を、動き出すまで進める。いなければ null。</summary>
    private FieldAgv? FindMoving()
    {
        foreach (var agv in _agvs.Where(a => a is { HasWork: true, Alarm: false, Lost: false, CarriedAway: false, Rebooted: false }))
        {
            for (var tries = 0; tries < 3 && agv is { HasWork: true, MovingTo: [] }; tries++)
            {
                agv.Progress();
            }

            if (agv is { HasWork: true, MovingTo: [_] })
            {
                return agv;
            }
        }

        return null;
    }

    /// <summary>
    /// 動いている途中の AGV が、本当の位置を見失う：十字を見落として1枚先まで行くか、違うパネルに着く。ほかの現物がいるところへは行かない
    /// （ぶつかったら、ぶつかったところで止まる。見失った AGV とのぶつかりは、システムには防げない）。
    /// </summary>
    private void LosePosition(FieldAgv agv, string target)
    {
        // 十字を通り過ぎたら、行き先の隣（来たほうを除く）。違うパネルに着くなら、出発したパネルの隣（行き先を除く）
        var taken = _agvs.SelectMany(a => a.Occupied).ToHashSet();
        (bool Overrun, string Place)[] places = [.. Neighbors(target).Select(p => (true, p)), .. Neighbors(agv.Panel).Select(p => (false, p))];
        places = [.. places.Where(p => !taken.Contains(p.Place))];
        if (places.Length == 0)
        {
            return;
        }

        var (overrun, place) = places[_random.Next(places.Length)];
        var what = overrun ? "十字を通り過ぎた" : "違うパネルに着いた";
        Log($"{agv.Id} は、{target} へ向かっていたのに、{place} で止まった（{what}）");
        Count(what);
        if (overrun)
        {
            agv.Overrun(place);
        }
        else
        {
            agv.ArriveAtWrongPanel(place);
        }

        IEnumerable<string> Neighbors(string panel) => _map.Lines.Where(l => l.From == panel || l.To == panel).Select(l => l.From == panel ? l.To : l.From);
    }

    /// <summary>
    /// 位置リセットで AGV を置くパネル。見失っていなければ、今いるところ。見失っていて、いるパネルをほかの AGV が予約していたら（断られる）、
    /// 手で、その AGV が予約しているパネルへ動かす。どこにも置けなければ null。
    /// </summary>
    private string? WhereToReset(FieldAgv agv)
    {
        if (!agv.Lost)
        {
            return agv.Occupied[_random.Next(agv.Occupied.Count)];
        }

        var others = _agvs.Where(a => a != agv).ToArray();
        var taken = others.SelectMany(a => a.Occupied).Concat(others.SelectMany(a => _traffic.GetAgv(a.Id).ReservedPanels.Select(p => p.Value))).ToHashSet();
        string[] own = [agv.Panel, .. _traffic.GetAgv(agv.Id).ReservedPanels.Select(p => p.Value)];
        return own.FirstOrDefault(p => !taken.Contains(p) && _map.Panels.Any(m => m.Id == p));
    }

    /// <summary>
    /// マップを、同じ大きさか少し小さい、別のランダムなマップに差し替える。公開できる条件は、本物の公開（MapPublisher）と同じ：
    /// 走っている AGV と、途中で止まって指示が残っている AGV がなく、AGV がいるパネルと、これから使うパネル（予約、行き先）が新しい版にもある。
    /// </summary>
    private async Task ReplaceMapAsync()
    {
        for (var round = 0; round < 40 && _agvs.Any(IsMoving); round++)
        {
            foreach (var agv in _agvs)
            {
                await PollAsync(agv, lost: false);
                agv.Progress();
                Verify();
                await DeliverAsync(agv, trouble: 99);
                Verify();
            }
        }

        var rows = _map.Panels.Max(p => int.Parse(p.Id[1..3], CultureInfo.InvariantCulture)) + 1;
        var columns = _map.Panels.Max(p => int.Parse(p.Id[4..6], CultureInfo.InvariantCulture)) + 1;
        var map = RandomMap.Create(_random.Next(1, 100_000), Math.Max(2, rows - _random.Next(2)), Math.Max(2, columns - _random.Next(2)));
        var panels = map.Panels.Select(p => p.Id).ToHashSet();
        if (_agvs.Any(IsMoving) || _agvs.Select(a => _traffic.GetAgv(a.Id)).Any(v => v.Position is KnownAgvPosition { Panel: var at } && v.PanelsInUse.Append(at).Any(p => !panels.Contains(p.Value))))
        {
            Count("マップの差し替えが断られた");
            return;
        }

        Log($"マップを差し替えた：{map}");
        Count("マップの差し替え");
        (_map, _published) = (map, SnapshotOf(map));
        _store.Publish(_published);
        var router = new ExhaustiveRouter(map, 500, 250, 90);
        _agvs.ForEach(a => a.UseMap(router));
        await _traffic.MapPublishedAsync(None);

        bool IsMoving(FieldAgv agv) => _traffic.GetAgv(agv.Id) is { State: AgvState.Moving } or { HasUnfinishedCommands: true };
    }

    /// <summary>行き止まりのパネルの半分ほどを待機パネル、残りを受け渡しパネルにした、公開する版。</summary>
    private MapSnapshot SnapshotOf(RandomMap map)
    {
        HashSet<string> standbys = [.. map.Panels.Where(_ => _random.Next(2) == 0).Select(p => p.Id)];
        return map.ToSnapshot(standbys.Contains).Snapshot;
    }

    private async Task WaitAsync(TimeSpan time)
    {
        _clock.Advance(time);
        await _traffic.WhenTimersIdleAsync();
    }

    /// <summary>サーバーを再起動する：残したものだけから、同じ予約と位置に戻る。</summary>
    private void RestartServer()
    {
        Log("サーバーを再起動");
        Count("サーバーの再起動");
        var before = _agvs.Select(a => Kept(a.Id)).ToArray();
        _traffic.Dispose();
        _traffic = StartServer();
        _link = new AgvLink(_traffic);
        _agvs.ForEach(a => Register(a.Id));
        Require(before.SequenceEqual(_agvs.Select(a => Kept(a.Id))), $"再起動で、位置か予約か、止まっている状態が変わりました。前：{string.Join(" / ", before)}、後：{string.Join(" / ", _agvs.Select(a => Kept(a.Id)))}");

        string Kept(AgvSerialNumber id)
        {
            var view = _traffic.GetAgv(id);
            // 走行中は、まだ渡していない区間を忘れて待機中になることがある（行き先は、配車が頼み直す）
            return $"{id} {view.Control} キャリア {(view.CarrierRaised, view.CarrierMoving)} {view.Position} {(view.State == AgvState.Moving ? AgvState.Idle : view.State)} {string.Join("、", view.ReservedPanels.Select(p => p.Value).Order(StringComparer.Ordinal))}";
        }
    }

    private TrafficService StartServer() =>
        TrafficFactory.Create(_store, _events, _clock, commandNumbers: _numbers, planning: _options, controlStatuses: _controls, travels: _travels);

    private void Register(AgvSerialNumber id) => _traffic.RegisterAgv(id, TrafficFactory.Motion, _specialAgvs.Contains(id));

    /// <summary>安全：現物の AGV が使っているパネル（動いている途中なら両側）は、その AGV が予約している。ぶつからない。</summary>
    private void Verify()
    {
        foreach (var agv in _agvs.Where(a => !a.Lost))
        {
            var reserved = _traffic.GetAgv(agv.Id).ReservedPanels.Select(p => p.Value).ToArray();
            Require(agv.Occupied.All(reserved.Contains), $"{agv.Id} が、予約していないパネルにいます（いる：{string.Join("、", agv.Occupied)}、予約：{string.Join("、", reserved)}）。");
            Require(!agv.CarriedAway || reserved.Length == 0, $"切り離して運び出した {agv.Id} が、予約を持ったままです（{string.Join("、", reserved)}）。");
        }

        var shared = _agvs.Where(a => !a.Lost).SelectMany(a => a.Occupied).GroupBy(p => p).FirstOrDefault(g => g.Count() > 1);
        Require(shared is null, $"{shared?.Key} に、2台がいます。");
    }

    /// <summary>行き止まりなら、入ってくる向き。ほかは、たいていラインに沿った向き。</summary>
    private int HeadingAt(string panel)
    {
        RandomLine[] lines = [.. _map.Lines.Where(l => l.From == panel || l.To == panel)];
        var heading = _random.Next(10) == 0 ? _random.Next(360) : (lines[_random.Next(lines.Length)].Heading + (_random.Next(2) * 180)) % 360;
        return EntryOr(panel, heading);
    }

    /// <summary>行き止まりのパネルなら入ってくる向き、ほかは渡した向き。</summary>
    private int EntryOr(string panel, int heading) =>
        _map.Panels.Single(p => p.Id == panel).Kind == RandomPanelKind.DeadEnd ? _published.EntryHeadingOf(new(panel)).Degrees : heading;

    private void Require(bool condition, string message) => Assert.True(condition, $"{message}{(condition ? "" : Environment.NewLine + this)}");

    private void Log(string message) => _log.Add(message);

    private void Count(string what) => Counts[what] = Counts.GetValueOrDefault(what) + 1;
}
