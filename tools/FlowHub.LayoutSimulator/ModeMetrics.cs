using System.Globalization;

namespace FlowHub.LayoutSimulator;

/// <summary>AGV が、止まって待っているわけ（モードを比べる数字のための分け方）。</summary>
internal enum AgvHold
{
    /// <summary>待っていない。</summary>
    None,

    /// <summary>予約待ち：行き先があるのに、パネルが空かずに止まっている（受け渡しパネルの手前で待つのも、ここ）。</summary>
    Reservation,

    /// <summary>搬送元の受け渡しパネルで、積む受け渡しが終わるのを待っている。</summary>
    TransferAtSource,

    /// <summary>搬送先の受け渡しパネルで、降ろす受け渡しが終わるのを待っている（積んだまま）。</summary>
    TransferAtDestination,
}

/// <summary>ある時刻に見た、AGV 1台。</summary>
/// <param name="DistanceMm">これまでに走った距離の合計（交通整理が数えたもの）。</param>
/// <param name="Loaded">ワークを積んでいるか。</param>
internal sealed record AgvSample(string Agv, long DistanceMm, bool Loaded, AgvHold Hold);

/// <summary>待った時間の、回数・平均・真ん中の値・最大。</summary>
internal sealed record WaitStats(int Count, TimeSpan Average, TimeSpan Median, TimeSpan Longest)
{
    /// <summary>真ん中の値は、偶数個なら真ん中の2つの平均。1つもなければ、どれも 0。</summary>
    public static WaitStats Of(IReadOnlyCollection<TimeSpan> waits)
    {
        ArgumentNullException.ThrowIfNull(waits);
        if (waits.Count == 0)
        {
            return new WaitStats(0, TimeSpan.Zero, TimeSpan.Zero, TimeSpan.Zero);
        }

        var sorted = waits.Order().ToArray();
        var median = sorted.Length % 2 == 1 ? sorted[sorted.Length / 2] : (sorted[(sorted.Length / 2) - 1] + sorted[sorted.Length / 2]) / 2;
        return new WaitStats(sorted.Length, TimeSpan.FromTicks(sorted.Sum(w => w.Ticks) / sorted.Length), median, sorted[^1]);
    }
}

/// <summary>装置1台の数字。</summary>
/// <param name="PickupWait">取り待ち（加工が終わってから、AGV が積み終えるまで）。</param>
/// <param name="Empty">空いていた時間（装置の上に、ワークが1個もない）。</param>
/// <param name="Processing">加工していた時間（加工中のワークが、1個以上ある）。</param>
internal sealed record DeviceUse(WaitStats PickupWait, TimeSpan Empty, TimeSpan Processing)
{
    /// <summary>稼働率（加工していた時間 ÷ 数えた時間）。</summary>
    public double Utilization(TimeSpan measured) => measured > TimeSpan.Zero ? Processing / measured : 0;
}

/// <summary>コネクテッドだけの数字（スタンダードでは、どれも 0）。</summary>
/// <param name="Prepositioned">先回りで、AGV を寄せた回数（もう寄せる先にいた AGV を、寄せ終えたものとして覚えた回も数える）。</param>
/// <param name="PrepositionServed">寄せたあと、その装置から積む頼みが来て、役目を終えた回数。</param>
/// <param name="PrepositionGaveUp">寄せたが、頼みが来ずにやめた回数。</param>
/// <param name="PrepositionOtherEnds">そのほかのわけで先回りを終えた回数（どかされた、見込みの時刻までに寄せられなかった、など）。</param>
/// <param name="HeldBack">積まずに待たせた頼みの数。</param>
/// <param name="HeldTime">待たせた時間の合計（待たせてから、配車へ頼むまで。流し終わりにまだ待っているものは、流し終わりまで）。</param>
/// <param name="ReleasedByLimit">待たせる期限を過ぎて、知らせを待たずに運んだ回数。</param>
/// <param name="StillHeld">流し終わりに、まだ待たせていた頼みの数。</param>
internal sealed record ConnectedExtras(
    int Prepositioned, int PrepositionServed, int PrepositionGaveUp, int PrepositionOtherEnds, int HeldBack, TimeSpan HeldTime, int ReleasedByLimit, int StillHeld);

/// <summary>
/// モードを比べるための、数えた結果。ならしの時間を除いた、数える時間のぶんだけ。
/// </summary>
/// <param name="Measured">数えた時間の長さ。</param>
/// <param name="Devices">装置ごとの数字。</param>
/// <param name="PickupWait">すべての装置を合わせた、取り待ち。</param>
/// <param name="Entered">数える時間の中に、入庫したワークの数。</param>
/// <param name="Shipped">数える時間の中に、出庫まで終わった（すべての工程を終えて、ローダーに降ろし終えた）ワークの数。</param>
/// <param name="AverageLeadTime">入庫から出庫までの平均（出庫したワークがなければ 0）。</param>
/// <param name="InSystemAtEnd">流し終わりに、入庫して、まだ出庫していなかったワークの数。</param>
/// <param name="LastShippedAfter">最後に出庫したのが、流し始めから何分のところか（止まったままになった時刻を読むため。1個も出庫していなければ 0）。</param>
/// <param name="DistanceMm">AGV が走った距離の合計。</param>
/// <param name="EmptyDistanceMm">そのうち、空で走った距離。</param>
/// <param name="ReservationWaitEmpty">予約待ちで止まっていた時間（空）。</param>
/// <param name="ReservationWaitLoaded">予約待ちで止まっていた時間（積んだまま）。</param>
/// <param name="TransferWaitAtSource">搬送元の受け渡しパネルで、積む受け渡しが終わるのを待った時間。</param>
/// <param name="TransferWaitAtDestination">搬送先の受け渡しパネルで、降ろす受け渡しが終わるのを待った時間（積んだまま）。</param>
/// <param name="Refused">上位の役の頼みを、システムが断った回数。</param>
internal sealed record ModeReport(
    TimeSpan Measured,
    IReadOnlyDictionary<string, DeviceUse> Devices,
    WaitStats PickupWait,
    int Entered,
    int Shipped,
    TimeSpan AverageLeadTime,
    int InSystemAtEnd,
    TimeSpan LastShippedAfter,
    long DistanceMm,
    long EmptyDistanceMm,
    TimeSpan ReservationWaitEmpty,
    TimeSpan ReservationWaitLoaded,
    TimeSpan TransferWaitAtSource,
    TimeSpan TransferWaitAtDestination,
    ConnectedExtras Connected,
    int Refused)
{
    /// <summary>1時間あたりに出庫したワークの数。</summary>
    public double ShippedPerHour => Measured > TimeSpan.Zero ? Shipped / Measured.TotalHours : 0;

    /// <summary>装置の空いていた時間の合計。</summary>
    public TimeSpan DeviceEmpty => TimeSpan.FromTicks(Devices.Values.Sum(d => d.Empty.Ticks));

    /// <summary>装置の稼働率の平均（装置がなければ 0）。</summary>
    public double AverageUtilization => Devices.Count > 0 ? Devices.Values.Average(d => d.Utilization(Measured)) : 0;

    /// <summary>中身を、決まった順の文字にする（同じ結果かを比べるため）。</summary>
    public string Describe() => string.Join('\n',
        [
            string.Create(CultureInfo.InvariantCulture, $"{Measured} {PickupWait} {Entered} {Shipped} {AverageLeadTime} {InSystemAtEnd} {LastShippedAfter} {DistanceMm} {EmptyDistanceMm}"),
            string.Create(CultureInfo.InvariantCulture, $"{ReservationWaitEmpty} {ReservationWaitLoaded} {TransferWaitAtSource} {TransferWaitAtDestination} {Connected} {Refused}"),
            .. Devices.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key} {p.Value}"),
        ]);
}

/// <summary>
/// モードを比べるための数字を集める。スタンダードでもコネクテッドでも、同じ決まりで数える：装置とローダーで起きたこと（シミュレーションの中の装置が知っている、現物の動き）と、
/// 時刻を進めるたびに見た AGV の様子から数え、システムの中の覚え（モードで違う）は使わない。数えるのは、ならしの時間のあと（数え始めから）だけ。
/// </summary>
/// <remarks>
/// - 取り待ちは、AGV が積み終えた時刻が、数える時間の中のものを数える（加工が終わったのが、ならしの時間でも）。
/// - 装置の時間（空いていた、加工していた）と、AGV が待った時間は、数える時間の中のぶんだけを足す。AGV の様子は、見た様子が、次に見るまで続いたものとして足す。
/// - AGV の走った距離は、前に見たときからの差を、前に見たときに積んでいたかで分けて足す（積み降ろしのあいだは走らないので、ずれない）。
/// - コネクテッドの数字は、知らせ（先回りの判断、待たせた、配車へ頼んだ）の時刻が、数える時間の中のものを数える。
/// </remarks>
internal sealed class ModeMetrics
{
    private readonly DateTimeOffset _start;
    private readonly DateTimeOffset _measureFrom;
    private readonly Dictionary<string, DeviceState> _devices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _enteredAt = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DateTimeOffset> _finishedAt = new(StringComparer.Ordinal);
    private readonly List<TimeSpan> _leadTimes = [];
    private readonly Dictionary<string, AgvSample> _lastSamples = new(StringComparer.Ordinal);
    private readonly Dictionary<AgvHold, TimeSpan> _emptyHold = [];
    private readonly Dictionary<AgvHold, TimeSpan> _loadedHold = [];
    private readonly Dictionary<string, DateTimeOffset> _heldSince = new(StringComparer.Ordinal);
    private DateTimeOffset _lastObservedAt;
    private DateTimeOffset? _lastShippedAt;
    private int _entered;
    private long _distance;
    private long _emptyDistance;
    private int _prepositioned;
    private int _served;
    private int _gaveUp;
    private int _otherEnds;
    private int _heldBack;
    private TimeSpan _heldTime;
    private int _releasedByLimit;
    private int _refused;

    /// <param name="start">流し始めの時刻。</param>
    /// <param name="measureFrom">数え始めの時刻（流し始め ＋ ならしの時間）。</param>
    /// <param name="devices">ワークを扱う装置（1個も運ばれなかった装置も、空いていた時間を出すため）。</param>
    public ModeMetrics(DateTimeOffset start, DateTimeOffset measureFrom, IEnumerable<string> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        _start = start;
        _measureFrom = measureFrom;
        _lastObservedAt = DateTimeOffset.MinValue;
        foreach (var device in devices)
        {
            _devices[device] = new DeviceState(measureFrom);
        }
    }

    /// <summary>ワークが、ローダーに入庫した。</summary>
    public void Entered(string work, DateTimeOffset now)
    {
        _enteredAt[work] = now;
        _entered += Counts(now) ? 1 : 0;
    }

    /// <summary>AGV が、装置にワークを降ろし終えた（加工の始まり）。</summary>
    public void Arrived(string device, string work, DateTimeOffset now)
    {
        var state = Advance(device, now);
        state.Held++;
        state.Processing++;
    }

    /// <summary>装置が、ワークの加工を終えた（取り待ちの始まり）。</summary>
    public void Finished(string device, string work, DateTimeOffset now)
    {
        Advance(device, now).Processing--;
        _finishedAt[work] = now;
    }

    /// <summary>AGV が、装置からワークを積み終えた（取り待ちの終わり）。</summary>
    public void PickedUp(string device, string work, DateTimeOffset now)
    {
        var state = Advance(device, now);
        state.Held--;
        if (_finishedAt.Remove(work, out var finishedAt))
        {
            if (Counts(now))
            {
                state.PickupWaits.Add(now - finishedAt);
            }
        }
        else
        {
            state.Processing--; // 加工が終わる前に積んだ（上位の頼みの搬送は、加工中でも積ませる）：取り待ちには数えない
        }
    }

    /// <summary>すべての工程を終えたワークを、AGV がローダーに降ろし終えた（出庫）。</summary>
    public void Shipped(string work, DateTimeOffset now)
    {
        _lastShippedAt = now;
        if (_enteredAt.Remove(work, out var enteredAt) && Counts(now))
        {
            _leadTimes.Add(now - enteredAt);
        }
    }

    /// <summary>今の AGV の様子を見せる。前に見た様子が、今まで続いたものとして、時間と距離を足す。</summary>
    public void Observe(DateTimeOffset now, IReadOnlyList<AgvSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);
        var counts = _lastObservedAt >= _measureFrom; // 前に見たのが数え始めよりあとなら、そこからの差は、数える時間の中のぶん
        AccumulateAgvs(now);
        foreach (var sample in samples)
        {
            if (_lastSamples.TryGetValue(sample.Agv, out var before) && counts)
            {
                var moved = sample.DistanceMm - before.DistanceMm;
                _distance += moved;
                _emptyDistance += before.Loaded ? 0 : moved;
            }

            _lastSamples[sample.Agv] = sample;
        }
    }

    /// <summary>コネクテッド：先回りで、AGV を寄せた。</summary>
    public void Prepositioned(DateTimeOffset now) => _prepositioned += Counts(now) ? 1 : 0;

    /// <summary>コネクテッド：先回りを終えた。</summary>
    /// <param name="reason">終えたわけ（Served ＝ 積む頼みが来た、GaveUp ＝ 頼みが来ずにやめた、ほか）。</param>
    public void PrepositionEnded(DateTimeOffset now, string reason)
    {
        if (!Counts(now))
        {
            return;
        }

        switch (reason)
        {
            case "Served":
                _served++;
                break;
            case "GaveUp":
                _gaveUp++;
                break;
            default:
                _otherEnds++;
                break;
        }
    }

    /// <summary>コネクテッド：頼みを、積まずに待たせた。同じ頼みの知らせが重なっても、1回に数える。</summary>
    public void HeldBack(string command, DateTimeOffset now)
    {
        if (_heldSince.TryAdd(command, now))
        {
            _heldBack += Counts(now) ? 1 : 0;
        }
    }

    /// <summary>コネクテッド：待たせていた頼みを、配車へ頼んだ。</summary>
    /// <param name="byLimit">待たせる期限を過ぎたので、知らせを待たずに頼んだか。</param>
    public void Released(string command, DateTimeOffset now, bool byLimit)
    {
        if (_heldSince.Remove(command, out var since) && Counts(now))
        {
            _heldTime += now - Later(since, _measureFrom);
            _releasedByLimit += byLimit ? 1 : 0;
        }
    }

    /// <summary>上位の役の頼みを、システムが断った。</summary>
    public void Refused(DateTimeOffset now) => _refused += Counts(now) ? 1 : 0;

    /// <summary>流し終えた。最後に見た様子が終わりまで続いたものとして足し、結果をまとめる。</summary>
    public ModeReport Finish(DateTimeOffset end)
    {
        AccumulateAgvs(end);
        var devices = _devices.ToDictionary(
            p => p.Key,
            p =>
            {
                var (empty, processing) = p.Value.Until(end);
                return new DeviceUse(WaitStats.Of(p.Value.PickupWaits), empty, processing);
            },
            StringComparer.Ordinal);
        var stillHeld = end >= _measureFrom ? _heldSince.Values.ToArray() : [];
        return new ModeReport(
            end > _measureFrom ? end - _measureFrom : TimeSpan.Zero,
            devices,
            WaitStats.Of([.. _devices.Values.SelectMany(d => d.PickupWaits)]),
            _entered,
            _leadTimes.Count,
            _leadTimes.Count > 0 ? TimeSpan.FromTicks(_leadTimes.Sum(t => t.Ticks) / _leadTimes.Count) : TimeSpan.Zero,
            _enteredAt.Count,
            _lastShippedAt is { } last ? last - _start : TimeSpan.Zero,
            _distance,
            _emptyDistance,
            _emptyHold.GetValueOrDefault(AgvHold.Reservation),
            _loadedHold.GetValueOrDefault(AgvHold.Reservation),
            _emptyHold.GetValueOrDefault(AgvHold.TransferAtSource) + _loadedHold.GetValueOrDefault(AgvHold.TransferAtSource),
            _emptyHold.GetValueOrDefault(AgvHold.TransferAtDestination) + _loadedHold.GetValueOrDefault(AgvHold.TransferAtDestination),
            new ConnectedExtras(
                _prepositioned, _served, _gaveUp, _otherEnds, _heldBack,
                _heldTime + TimeSpan.FromTicks(stillHeld.Sum(since => (end - Later(since, _measureFrom)).Ticks)),
                _releasedByLimit, stillHeld.Length),
            _refused);
    }

    private bool Counts(DateTimeOffset now) => now >= _measureFrom;

    private static DateTimeOffset Later(DateTimeOffset a, DateTimeOffset b) => a > b ? a : b;

    private DeviceState Advance(string device, DateTimeOffset now)
    {
        if (!_devices.TryGetValue(device, out var state))
        {
            state = new DeviceState(_measureFrom);
            _devices[device] = state;
        }

        state.Advance(now);
        return state;
    }

    /// <summary>前に見た AGV の様子が続いた時間（数える時間の中のぶん）を足す。</summary>
    private void AccumulateAgvs(DateTimeOffset now)
    {
        var from = Later(_lastObservedAt, _measureFrom);
        _lastObservedAt = now;
        if (now <= from)
        {
            return;
        }

        foreach (var sample in _lastSamples.Values.Where(s => s.Hold != AgvHold.None))
        {
            var times = sample.Loaded ? _loadedHold : _emptyHold;
            times[sample.Hold] = times.GetValueOrDefault(sample.Hold) + (now - from);
        }
    }

    /// <summary>装置1台の、今の様子と、足した時間。</summary>
    private sealed class DeviceState(DateTimeOffset measureFrom)
    {
        private DateTimeOffset _at = measureFrom;
        private TimeSpan _empty;
        private TimeSpan _processing;

        /// <summary>装置の上のワークの数。</summary>
        public int Held { get; set; }

        /// <summary>そのうち、加工中のワークの数。</summary>
        public int Processing { get; set; }

        public List<TimeSpan> PickupWaits { get; } = [];

        /// <summary>今の様子が、その時刻まで続いたものとして、時間を足す（数え始めより前のぶんは足さない）。</summary>
        public void Advance(DateTimeOffset now)
        {
            if (now <= _at)
            {
                return;
            }

            _empty += Held == 0 ? now - _at : TimeSpan.Zero;
            _processing += Processing > 0 ? now - _at : TimeSpan.Zero;
            _at = now;
        }

        public (TimeSpan Empty, TimeSpan Processing) Until(DateTimeOffset end)
        {
            Advance(end);
            return (_empty, _processing);
        }
    }
}
