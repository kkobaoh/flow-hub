using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.LayoutSimulator;

/// <summary>AGV の使われ方。</summary>
internal enum AgvActivity
{
    /// <summary>予約待ち：行き先があるのに進めず、止まっている（塞がれて計画が立たないのも含む。ものを載せていても、こちら）。</summary>
    WaitingForReservation,

    /// <summary>充電：充電ピンのあるパネルに止まっている。</summary>
    Charging,

    /// <summary>運んでいる：ものを載せている（受け渡し中を含む）。</summary>
    Carrying,

    /// <summary>空で走っている：ものを載せずに動いている（キャリアの上げ下げを含む）。</summary>
    TravelingEmpty,

    /// <summary>待機：上のどれでもなく、止まっている。</summary>
    Idle,

    /// <summary>そのほか：システムが動かせない（位置リセット中、緊急停止中、異常、未登録）。</summary>
    Other,
}

/// <summary>AGV の使われ方の分け方。止まっているわけを先に見る。</summary>
internal static class AgvActivities
{
    /// <param name="onChargingPin">今いるパネルに充電ピンがあるか。</param>
    /// <param name="loaded">ものを載せているか。</param>
    public static AgvActivity Of(AgvView view, bool onChargingPin, bool loaded)
    {
        ArgumentNullException.ThrowIfNull(view);
        switch (view.State)
        {
            case AgvState.Idle:
            case AgvState.Moving:
                break;
            case AgvState.Unregistered:
            case AgvState.ResettingPosition:
            case AgvState.EmergencyStopped:
            case AgvState.Error:
                return AgvActivity.Other;
            default:
                throw new InvalidOperationException($"想定していない AGV の状態です：{view.State}");
        }

        var stopped = view.State == AgvState.Idle && !view.CarrierMoving;
        return stopped && view.Waiting is not NotWaiting ? AgvActivity.WaitingForReservation
            : stopped && onChargingPin ? AgvActivity.Charging
            : loaded ? AgvActivity.Carrying
            : !stopped ? AgvActivity.TravelingEmpty
            : AgvActivity.Idle;
    }
}

/// <summary>搬送の、数えるうえでの段階。</summary>
internal enum TransportPhase
{
    /// <summary>まだ届いていない（割り当て待ちか、運んでいる途中）。</summary>
    Underway,

    /// <summary>搬送先で降ろし終えた。</summary>
    Unloaded,

    /// <summary>中断している。</summary>
    Interrupted,
}

/// <summary>搬送で運ぶものの種類。</summary>
internal enum TransportKind
{
    /// <summary>消耗品（プレートも含む）。</summary>
    Consumable,

    /// <summary>ワーク。</summary>
    Work,
}

/// <summary>ある時刻に見た、搬送1件。</summary>
internal sealed record TransportObservation(TransportId Transport, DateTimeOffset NeededBy, TransportPhase Phase)
{
    /// <summary>運ぶものの種類（要求元で決まる）。</summary>
    public TransportKind Kind { get; init; } = TransportKind.Consumable;
}

/// <summary>ワークが、数えるうえでどこにいるか。</summary>
internal enum WorkSpot
{
    /// <summary>下のどれでもない（ローダーで待っている、運んでいる、加工中など）。</summary>
    Other,

    /// <summary>装置の上で、加工が終わって運び出しを待っている。</summary>
    FinishedOnDevice,

    /// <summary>すべての工程を終えて、ローダーに出庫した（人が取り出すのを待っている）。</summary>
    Shipped,
}

/// <summary>ある時刻に見た、ワーク1個。</summary>
/// <param name="EnteredAt">入庫した時刻。</param>
/// <param name="Device">装置の上にいるときの、装置。装置の上でなければ null。</param>
internal sealed record WorkObservation(string Id, DateTimeOffset EnteredAt, WorkSpot Spot, string? Device);

/// <summary>届いた搬送の数と、必要時刻から届くまでの時間。</summary>
internal sealed record TransportStats(int Delivered, TimeSpan AverageWait, TimeSpan LongestWait)
{
    public static TransportStats None { get; } = new(0, TimeSpan.Zero, TimeSpan.Zero);
}

/// <summary>ある時刻に見た、AGV 1台。</summary>
/// <param name="Waiting">待っているわけ（予約待ちのときに、どのパネルかを数える）。</param>
internal sealed record AgvObservation(AgvSerialNumber Agv, AgvActivity Activity, AgvWaiting Waiting);

/// <summary>ある時刻に見た、システムの様子。次に見るまで、この様子が続いたものとして時間を数える。</summary>
/// <param name="Transports">配車の搬送の一覧にあるもの。</param>
/// <param name="StoppedDevices">消耗品がなくて止まっている装置。</param>
internal sealed record Observation(IReadOnlyList<TransportObservation> Transports, IReadOnlyList<AgvObservation> Agvs, IReadOnlyList<string> StoppedDevices)
{
    /// <summary>記録にあるワーク。</summary>
    public IReadOnlyList<WorkObservation> Works { get; init; } = [];

    /// <summary>ワークを待っている装置（ワークを扱う装置で、装置の上にワークがなく、向かっているワークもない）。</summary>
    public IReadOnlyList<string> IdleWorkDevices { get; init; } = [];
}

/// <summary>予約待ちの回数と時間。</summary>
internal sealed record PanelWait(int Count, TimeSpan Time);

/// <summary>
/// 数えた結果。ならしの時間を除いた、数える時間のぶんだけ。
/// </summary>
/// <param name="Measured">数えた時間の長さ。</param>
/// <param name="Delivered">数える時間の中に届いた（搬送先で降ろし終えた）搬送の数。</param>
/// <param name="AverageWait">必要時刻から届くまでの平均（届いた搬送がなければ 0）。</param>
/// <param name="LongestWait">必要時刻から届くまでの最大。</param>
/// <param name="Canceled">割り当てたあと、届く前に取りやめた数。</param>
/// <param name="Reissued">割り当て前に、配車の一覧からなくなった数（搬送計画が、やり直しの判断のたびに取りやめて出し直すぶん）。</param>
/// <param name="Interrupted">流し終わりに、中断したまま残っていた数。</param>
/// <param name="Remaining">流し終わりに、届かないまま残っていた数（中断を除く）。</param>
/// <param name="DeviceStopped">装置ごとの、止まった時間。</param>
/// <param name="AgvTime">AGV ごとの、使われ方ごとの時間。</param>
/// <param name="PanelWaits">パネルごとの、予約待ち（そのパネルが空くのを待った）の回数と時間。</param>
/// <param name="BlockedWait">塞がれて計画が立たずに待った回数と時間（どのパネルかは決まらない）。</param>
/// <param name="WaitCycles">待ちの輪が続いて、計画を立て直した回数。</param>
/// <param name="Escapes">待ちの輪を解くために、AGV を逃がした回数。</param>
internal sealed record RunReport(
    TimeSpan Measured,
    int Delivered,
    TimeSpan AverageWait,
    TimeSpan LongestWait,
    int Canceled,
    int Reissued,
    int Interrupted,
    int Remaining,
    IReadOnlyDictionary<string, TimeSpan> DeviceStopped,
    IReadOnlyDictionary<AgvSerialNumber, IReadOnlyDictionary<AgvActivity, TimeSpan>> AgvTime,
    IReadOnlyDictionary<PanelId, PanelWait> PanelWaits,
    PanelWait BlockedWait,
    int WaitCycles,
    int Escapes)
{
    /// <summary>1時間あたりに届いた数。</summary>
    public double DeliveredPerHour => Measured > TimeSpan.Zero ? Delivered / Measured.TotalHours : 0;

    /// <summary>ワークも流して数えたか（シナリオに works があるとき）。ワークの数字は、このときだけ報告に出す。</summary>
    public bool WorksIncluded { get; init; }

    /// <summary>運ぶものの種類ごとの、届いた搬送の数と、必要時刻から届くまでの時間（届いた搬送のある種類だけ）。</summary>
    public IReadOnlyDictionary<TransportKind, TransportStats> ByKind { get; init; } = new Dictionary<TransportKind, TransportStats>();

    /// <summary>数える時間の中に出庫した（すべての工程を終えてローダーに戻った）ワークの数。</summary>
    public int WorksShipped { get; init; }

    /// <summary>入庫から出庫までの平均（出庫したワークがなければ 0）。</summary>
    public TimeSpan AverageLeadTime { get; init; }

    /// <summary>入庫から出庫までの最大。</summary>
    public TimeSpan LongestLeadTime { get; init; }

    /// <summary>加工を終えてから運び出されるまでを数えた回数（運び出されたのが、数える時間の中のもの）。</summary>
    public int FinishedWaits { get; init; }

    /// <summary>加工を終えてから運び出されるまでの平均。</summary>
    public TimeSpan AverageFinishedWait { get; init; }

    /// <summary>加工を終えてから運び出されるまでの最大。</summary>
    public TimeSpan LongestFinishedWait { get; init; }

    /// <summary>ワークを扱う装置ごとの、ワークを待った時間。</summary>
    public IReadOnlyDictionary<string, TimeSpan> WorkDeviceIdle { get; init; } = new Dictionary<string, TimeSpan>();

    /// <summary>1時間あたりに出庫したワークの数。</summary>
    public double WorksShippedPerHour => Measured > TimeSpan.Zero ? WorksShipped / Measured.TotalHours : 0;

    /// <summary>その種類の搬送の数字（届いた搬送がなければ、0 件）。</summary>
    public TransportStats Of(TransportKind kind) => ByKind.GetValueOrDefault(kind, TransportStats.None);

    /// <summary>中身を、決まった順の文字にする（同じ結果かを比べるため）。</summary>
    public string Describe() => string.Join('\n',
        [
            $"{Measured} {Delivered} {AverageWait} {LongestWait} {Canceled} {Reissued} {Interrupted} {Remaining} {BlockedWait} {WaitCycles} {Escapes}",
            .. DeviceStopped.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key} {p.Value}"),
            .. AgvTime.OrderBy(p => p.Key.Value, StringComparer.Ordinal).Select(p => $"{p.Key} {string.Join(' ', p.Value.OrderBy(a => a.Key).Select(a => $"{a.Key}={a.Value}"))}"),
            .. PanelWaits.OrderBy(p => p.Key.Value, StringComparer.Ordinal).Select(p => $"{p.Key} {p.Value}"),
            .. ByKind.OrderBy(p => p.Key).Select(p => $"{p.Key} {p.Value}"),
            $"{WorksIncluded} {WorksShipped} {AverageLeadTime} {LongestLeadTime} {FinishedWaits} {AverageFinishedWait} {LongestFinishedWait}",
            .. WorkDeviceIdle.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key} {p.Value}"),
        ]);

    public bool Equals(RunReport? other) => other is not null && Describe() == other.Describe();

    public override int GetHashCode() => HashCode.Combine(Measured, Delivered, LongestWait);
}

/// <summary>
/// 構成を比べるための数字を集める。時刻を進めるたびに、そのときの様子（<see cref="Observation"/>）を見せ、搬送の完了・取りやめと、
/// 待ちの輪の知らせを伝える。数えるのは、ならしの時間のあと（数える時間の始まりから）だけ。
/// </summary>
/// <remarks>
/// - 搬送は、届いた時刻（搬送先で降ろし終えたのを見た時刻。見ないまま完了したら、完了の時刻）が数える時間の中なら数える。必要時刻がならしの時間でも数える。
/// - 待ち時間は、必要時刻（不足を見つけた、回収を決めた時刻）から、届いた時刻まで。配車に頼んだ時刻からは測らない
///   （搬送計画は、割り当て前の要求を、やり直しの判断のたびに取りやめて出し直すので、頼んだ時刻は何度も変わる。必要時刻は変わらない）。
/// - 必要時刻は、不足を見つけた時刻なので、届くのは必ずそのあと。「間に合わなかった数」は数えない。
/// - 届く前に取りやめの知らせが来た搬送は、取りやめに数える。知らせなしに一覧からなくなった搬送（割り当て前の出し直し）は、別に数える。
/// - 時間（装置が止まった、AGV の使われ方、予約待ち）は、見た様子が、次に見るまで続いたものとして足す。
/// - 予約待ちの回数は、待ち始めたのが数える時間の中のものを数える。
/// </remarks>
internal sealed class RunMetrics
{
    private readonly DateTimeOffset _measureFrom;
    private readonly Dictionary<TransportId, Tracked> _underway = [];
    private readonly HashSet<TransportId> _delivered = [];
    private readonly List<(TransportKind Kind, TimeSpan Wait)> _waits = [];
    private readonly HashSet<string> _shipped = [];
    private bool _worksIncluded;
    private readonly List<TimeSpan> _leadTimes = [];
    private readonly Dictionary<string, DateTimeOffset> _finishedSince = [];
    private readonly List<TimeSpan> _finishedWaits = [];
    private readonly Dictionary<string, TimeSpan> _workDeviceIdle = [];
    private readonly Dictionary<string, TimeSpan> _deviceStopped = [];
    private readonly Dictionary<AgvSerialNumber, Dictionary<AgvActivity, TimeSpan>> _agvTime = [];
    private readonly Dictionary<PanelId, PanelWait> _panelWaits = [];
    private PanelWait _blockedWait = new(0, TimeSpan.Zero);
    private Observation _last = new([], [], []);
    private DateTimeOffset _lastAt;
    private int _reissued;
    private int _canceled;
    private int _waitCycles;
    private int _escapes;

    public RunMetrics(DateTimeOffset measureFrom)
    {
        _measureFrom = measureFrom;
        _lastAt = measureFrom;
    }

    /// <summary>今の様子を見せる。前に見た様子が、今まで続いたものとして時間を足す。</summary>
    public void Observe(DateTimeOffset now, Observation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);
        Accumulate(now);

        var listed = observation.Transports.Select(t => t.Transport).ToHashSet();
        foreach (var gone in _underway.Keys.Where(id => !listed.Contains(id)).ToArray())
        {
            _underway.Remove(gone); // 完了や取りやめの知らせなしに一覧からなくなった（割り当て前の出し直し）
            _reissued += now >= _measureFrom ? 1 : 0;
        }

        foreach (var transport in observation.Transports.Where(t => !_delivered.Contains(t.Transport)))
        {
            _underway[transport.Transport] = new Tracked(transport.NeededBy, transport.Phase, transport.Kind);
            if (transport.Phase == TransportPhase.Unloaded)
            {
                Deliver(transport.Transport, now);
            }
        }

        _worksIncluded |= observation.Works.Count > 0 || observation.IdleWorkDevices.Count > 0;
        ObserveWorks(now, observation.Works);

        var before = _last.Agvs.ToDictionary(a => a.Agv, WaitKeyOf);
        foreach (var agv in observation.Agvs)
        {
            if (now >= _measureFrom && WaitKeyOf(agv) is { } key && !(before.TryGetValue(agv.Agv, out var previous) && previous == key))
            {
                AddWait(key, 1, TimeSpan.Zero);
            }
        }

        _last = observation;
    }

    /// <summary>
    /// ワークの出庫（初めて出庫したのを見た時刻）と、加工を終えてから運び出されるまで（終わったのを見てから、装置の上でなくなったのを見るまで）を数える。
    /// </summary>
    private void ObserveWorks(DateTimeOffset now, IReadOnlyList<WorkObservation> works)
    {
        foreach (var work in works.Where(w => w.Spot == WorkSpot.Shipped && _shipped.Add(w.Id)))
        {
            if (now >= _measureFrom)
            {
                _leadTimes.Add(now - work.EnteredAt);
            }
        }

        var finished = works.Where(w => w.Spot == WorkSpot.FinishedOnDevice).Select(w => w.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var (id, since) in _finishedSince.Where(p => !finished.Contains(p.Key)).ToArray())
        {
            _finishedSince.Remove(id);
            if (now >= _measureFrom)
            {
                _finishedWaits.Add(now - since);
            }
        }

        foreach (var id in finished)
        {
            _finishedSince.TryAdd(id, now);
        }
    }

    /// <summary>搬送が完了した。降ろし終えたのをまだ見ていなければ、今を届いた時刻にする。</summary>
    public void Completed(TransportId transport, DateTimeOffset now)
    {
        if (_underway.ContainsKey(transport))
        {
            Deliver(transport, now);
        }
    }

    /// <summary>割り当てたあとの搬送を取りやめた。届いたあとなら、数えない。</summary>
    public void Canceled(TransportId transport, DateTimeOffset now)
    {
        if (!_delivered.Contains(transport))
        {
            Cancel(transport, now);
        }
    }

    /// <summary>待ちの輪が続いて、計画を立て直した。</summary>
    public void WaitCycleDetected(DateTimeOffset now) => _waitCycles += now >= _measureFrom ? 1 : 0;

    /// <summary>待ちの輪を解くために、AGV を逃がした。</summary>
    public void Escaped(DateTimeOffset now) => _escapes += now >= _measureFrom ? 1 : 0;

    /// <summary>流し終えた。最後に見た様子が終わりまで続いたものとして時間を足し、結果をまとめる。</summary>
    public RunReport Finish(DateTimeOffset end)
    {
        Accumulate(end);
        var all = StatsOf([.. _waits.Select(w => w.Wait)]);
        return new RunReport(
            end > _measureFrom ? end - _measureFrom : TimeSpan.Zero,
            all.Delivered,
            all.AverageWait,
            all.LongestWait,
            _canceled,
            _reissued,
            _underway.Values.Count(t => t.Phase == TransportPhase.Interrupted),
            _underway.Values.Count(t => t.Phase != TransportPhase.Interrupted),
            new Dictionary<string, TimeSpan>(_deviceStopped),
            _agvTime.ToDictionary(p => p.Key, p => (IReadOnlyDictionary<AgvActivity, TimeSpan>)new Dictionary<AgvActivity, TimeSpan>(p.Value)),
            new Dictionary<PanelId, PanelWait>(_panelWaits),
            _blockedWait,
            _waitCycles,
            _escapes)
        {
            WorksIncluded = _worksIncluded,
            ByKind = _waits.GroupBy(w => w.Kind).ToDictionary(g => g.Key, g => StatsOf([.. g.Select(w => w.Wait)])),
            WorksShipped = _leadTimes.Count,
            AverageLeadTime = Average(_leadTimes),
            LongestLeadTime = _leadTimes.Count > 0 ? _leadTimes.Max() : TimeSpan.Zero,
            FinishedWaits = _finishedWaits.Count,
            AverageFinishedWait = Average(_finishedWaits),
            LongestFinishedWait = _finishedWaits.Count > 0 ? _finishedWaits.Max() : TimeSpan.Zero,
            WorkDeviceIdle = new Dictionary<string, TimeSpan>(_workDeviceIdle),
        };
    }

    private static TransportStats StatsOf(List<TimeSpan> waits) =>
        new(waits.Count, Average(waits), waits.Count > 0 ? waits.Max() : TimeSpan.Zero);

    private static TimeSpan Average(List<TimeSpan> times) =>
        times.Count > 0 ? TimeSpan.FromTicks(times.Sum(t => t.Ticks) / times.Count) : TimeSpan.Zero;

    private void Deliver(TransportId transport, DateTimeOffset now)
    {
        var tracked = _underway[transport];
        _underway.Remove(transport);
        _delivered.Add(transport);
        if (now < _measureFrom)
        {
            return;
        }

        _waits.Add((tracked.Kind, now - tracked.NeededBy));
    }

    private void Cancel(TransportId transport, DateTimeOffset now)
    {
        _underway.Remove(transport);
        _canceled += now >= _measureFrom ? 1 : 0;
    }

    /// <summary>前に見た様子が続いた時間（数える時間の中のぶん）を足す。</summary>
    private void Accumulate(DateTimeOffset now)
    {
        var from = _lastAt > _measureFrom ? _lastAt : _measureFrom;
        _lastAt = now;
        if (now <= from)
        {
            return;
        }

        var elapsed = now - from;
        foreach (var device in _last.StoppedDevices)
        {
            _deviceStopped[device] = _deviceStopped.GetValueOrDefault(device) + elapsed;
        }

        foreach (var device in _last.IdleWorkDevices)
        {
            _workDeviceIdle[device] = _workDeviceIdle.GetValueOrDefault(device) + elapsed;
        }

        foreach (var agv in _last.Agvs)
        {
            if (!_agvTime.TryGetValue(agv.Agv, out var times))
            {
                times = [];
                _agvTime[agv.Agv] = times;
            }

            times[agv.Activity] = times.GetValueOrDefault(agv.Activity) + elapsed;
            if (WaitKeyOf(agv) is { } key)
            {
                AddWait(key, 0, elapsed);
            }
        }
    }

    private void AddWait(WaitKey key, int count, TimeSpan time)
    {
        switch (key)
        {
            case PanelKey { Panel: var panel }:
                var wait = _panelWaits.GetValueOrDefault(panel, new PanelWait(0, TimeSpan.Zero));
                _panelWaits[panel] = new PanelWait(wait.Count + count, wait.Time + time);
                break;
            case BlockedKey:
                _blockedWait = new PanelWait(_blockedWait.Count + count, _blockedWait.Time + time);
                break;
            default:
                throw new InvalidOperationException($"想定していない待ちの種類です：{key}");
        }
    }

    /// <summary>予約待ちの AGV が、何を待っているか。予約待ちでなければ null（待ちがないことを、この中だけで表す）。</summary>
    private static WaitKey? WaitKeyOf(AgvObservation agv) => agv.Activity != AgvActivity.WaitingForReservation ? null : agv.Waiting switch
    {
        WaitingForTurn turn => new PanelKey(turn.Panel),
        BlockedByOthers => new BlockedKey(),
        NotWaiting => throw new InvalidOperationException($"{agv.Agv} は予約待ちなのに、待っているわけがありません。"),
        _ => throw new InvalidOperationException($"想定していない待ちのわけです：{agv.Waiting}"),
    };

    private abstract record WaitKey;

    private sealed record PanelKey(PanelId Panel) : WaitKey;

    private sealed record BlockedKey : WaitKey;

    private sealed record Tracked(DateTimeOffset NeededBy, TransportPhase Phase, TransportKind Kind);
}
