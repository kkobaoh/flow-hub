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
/// 緊急停止、AGV のエラー、AGV の再起動、サーバーの再起動、時間がたつ、人が直す（アラームクリア、位置リセット）。
/// 1手ごとに、現物の AGV が使っているパネルを、その AGV が予約していることを確かめる（<see cref="Verify"/>）。
/// </remarks>
internal sealed class RandomSite : IDisposable
{
    private static readonly CancellationToken None = CancellationToken.None;

    private readonly RandomMap _map;
    private readonly MapSnapshot _published;
    private readonly IMapEditor _store;
    private readonly Random _random;
    private readonly FakeTimeProvider _clock = TrafficFactory.Clock();
    private readonly TrafficPlanningOptions _options;
    private readonly InMemoryCommandNumberStore _numbers = new();
    private readonly InMemoryAgvTravelStore _travels = new();
    private readonly List<FieldAgv> _agvs = [];
    private readonly HashSet<AgvSerialNumber> _specialAgvs = [];
    private readonly List<string> _log = [];
    private TrafficService _traffic;
    private AgvLink _link;

    private RandomSite(int seed)
    {
        _map = RandomMap.Create(seed);
        _random = new Random(seed);
        HashSet<string> standbys = [.. _map.Panels.Where(_ => _random.Next(2) == 0).Select(p => p.Id)];
        _published = _map.ToSnapshot(standbys.Contains).Snapshot;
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
        await RunQuietlyAsync();
        foreach (var agv in _agvs)
        {
            Require(_traffic.GetAgv(agv.Id).State == AgvState.Idle && !agv.HasWork, $"人が直したのに、{agv.Id} が待機中に戻りません。");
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
            Require(view.Waiting is BlockedByOthers, $"{agv.Id} が、{destination} へ着かないまま、だまって止まりました（{view.State}、{view.Waiting}、経路 {string.Join("、", view.RoutePanels)}、マップの上では {_traffic.EstimateMoveCost(agv.Id, destination)}）。");
        }
    }

    public void Dispose() => _traffic.Dispose();

    /// <summary>失敗の文に出す、マップと、起きたことのすべて。</summary>
    public override string ToString() => string.Join(
        Environment.NewLine,
        ["AGV：", .. _agvs.Select(a => $"  {a}、予約 {string.Join("、", _traffic.GetAgv(a.Id).ReservedPanels)}、{_traffic.GetAgv(a.Id).State}"), "起きたこと：", .. _log.Select(l => $"  {l}"), $"{_map}"]);

    private async Task StepAsync(FieldAgv agv)
    {
        switch (_random.Next(1000))
        {
            case < 350:
                agv.Progress();
                break;
            case < 570:
                await PollAsync(agv, lost: _random.Next(10) == 0);
                break;
            case < 820:
                await DeliverAsync(agv, _random.Next(100));
                break;
            case < 880 when _traffic.DestinationOf(agv.Id) is null && !agv.Rebooted:
                await MoveAsync(agv, _map.Panels[_random.Next(_map.Panels.Count)].Id);
                break;
            case >= 880 and < 895:
                Log($"{agv.Id} を取りやめる");
                await _traffic.StopAgvAsync(agv.Id, "stop", None);
                break;
            case >= 895 and < 905:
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
            case >= 922 and < 965:
                await RepairAsync(agv);
                break;
            case >= 965 and < 990:
                await WaitAsync(TimeSpan.FromSeconds(_random.Next(1, 21)));
                break;
            case >= 990 and < 994:
                await _traffic.SetHasTransportAsync(agv.Id, _random.Next(2) == 0, None);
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
        const int Limit = 5000;
        var still = 0;
        for (var round = 0; still < EnoughSeconds; round++)
        {
            Require(round < Limit, "いつまでも落ち着きません。");
            var before = string.Join("、", _agvs);
            foreach (var agv in _agvs)
            {
                await RepairAsync(agv);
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
    private async Task PollAsync(FieldAgv agv, bool lost)
    {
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

    private async Task MoveAsync(FieldAgv agv, string destination)
    {
        var due = _random.Next(3) == 0 ? MoveDeadline.None : MoveDeadline.At(_clock.GetUtcNow().AddSeconds(_random.Next(300)));
        var result = await _traffic.MoveAgvAsync(agv.Id, new(destination), due, "move", None);
        Log($"{agv.Id} を {destination} へ：{result}");
        Count($"頼み：{result}");
    }

    /// <summary>
    /// 人が現物を見て直す。異常で止まっているか、再起動した AGV なら、十字の上へ動かして位置リセット（走行中と見えている間は、システムが断る）。緊急停止中なら、アラームクリア。
    /// </summary>
    private async Task RepairAsync(FieldAgv agv)
    {
        var state = _traffic.GetAgv(agv.Id).State;
        if (state != AgvState.Moving && (agv.Rebooted || (state == AgvState.Error && (agv.Alarm || !agv.HasWork))))
        {
            if (agv.MovingTo.Count > 0)
            {
                agv.PushByHand(agv.Occupied[_random.Next(2)]);
            }

            var heading = EntryOr(agv.Panel, agv.Heading);
            Log($"{agv.Id} を {agv.Panel}（{heading}度）に位置リセット");
            Count("位置リセット");
            Require(await _traffic.ResetPositionAsync(agv.Id, new KnownAgvPosition(new(agv.Panel), new(heading)), None), $"{agv.Id} が今いる {agv.Panel} への位置リセットが、断られました。");
        }
        else if (state == AgvState.EmergencyStopped)
        {
            Log($"{agv.Id} をアラームクリア");
            Count("アラームクリア");
            await _traffic.ClearAlarmAsync(agv.Id, None);
        }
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
            return $"{id} {view.Position} {(view.State == AgvState.Moving ? AgvState.Idle : view.State)} {string.Join("、", view.ReservedPanels.Select(p => p.Value).Order(StringComparer.Ordinal))}";
        }
    }

    private TrafficService StartServer() =>
        TrafficFactory.Create(_store, new IgnoringPublisher(), _clock, commandNumbers: _numbers, planning: _options, travels: _travels);

    private void Register(AgvSerialNumber id) => _traffic.RegisterAgv(id, TrafficFactory.Motion, _specialAgvs.Contains(id));

    /// <summary>安全：現物の AGV が使っているパネル（動いている途中なら両側）は、その AGV が予約している。ぶつからない。</summary>
    private void Verify()
    {
        foreach (var agv in _agvs)
        {
            var reserved = _traffic.GetAgv(agv.Id).ReservedPanels.Select(p => p.Value).ToArray();
            Require(agv.Occupied.All(reserved.Contains), $"{agv.Id} が、予約していないパネルにいます（いる：{string.Join("、", agv.Occupied)}、予約：{string.Join("、", reserved)}）。");
        }

        var shared = _agvs.SelectMany(a => a.Occupied).GroupBy(p => p).FirstOrDefault(g => g.Count() > 1);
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
