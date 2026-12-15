using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Domain;

/// <summary>加工の時間の実績1回：AGV が装置にワークを降ろし終えてから、「加工が終わった」の知らせまで。</summary>
internal sealed record HostProcessRun
{
    /// <exception cref="ArgumentOutOfRangeException">終わりが、始まりより前のとき。</exception>
    public HostProcessRun(DeviceSerialNumber device, DateTimeOffset startedAt, DateTimeOffset finishedAt)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentOutOfRangeException.ThrowIfLessThan(finishedAt, startedAt);
        Device = device;
        StartedAt = startedAt;
        FinishedAt = finishedAt;
    }

    public DeviceSerialNumber Device { get; }

    public DateTimeOffset StartedAt { get; }

    public DateTimeOffset FinishedAt { get; }

    public TimeSpan Duration => FinishedAt - StartedAt;
}

/// <summary>取りに来るまで待った実績1回：「加工が終わった」の知らせから、AGV が積み終えるまで。</summary>
internal sealed record HostPickupWait
{
    /// <exception cref="ArgumentOutOfRangeException">積み終えたのが、加工が終わったのより前のとき。</exception>
    public HostPickupWait(DeviceSerialNumber device, DateTimeOffset finishedAt, DateTimeOffset loadedAt)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentOutOfRangeException.ThrowIfLessThan(loadedAt, finishedAt);
        Device = device;
        FinishedAt = finishedAt;
        LoadedAt = loadedAt;
    }

    public DeviceSerialNumber Device { get; }

    public DateTimeOffset FinishedAt { get; }

    public DateTimeOffset LoadedAt { get; }

    public TimeSpan Duration => LoadedAt - FinishedAt;
}

/// <summary>装置の加工の時間の見積もり。</summary>
internal abstract record HostProcessEstimate
{
    private HostProcessEstimate()
    {
    }

    /// <summary>直近の実績の真ん中の値。</summary>
    /// <param name="Runs">もとにした実績の回数。</param>
    public sealed record Typical(TimeSpan Duration, int Runs) : HostProcessEstimate;

    /// <summary>実績が足りないので、見積もらない（先回りしない）。</summary>
    public sealed record NotEnough(int Runs) : HostProcessEstimate;
}

/// <summary>「加工が終わった」を受けたときの、実績の数え方。</summary>
internal abstract record HostProcessEnd
{
    private HostProcessEnd()
    {
    }

    /// <summary>実績に数えた。</summary>
    /// <param name="Kept">その装置の、覚えておく実績（古い順。数えたものが最後）。</param>
    public sealed record Measured(HostProcessRun Run, IReadOnlyList<HostProcessRun> Kept) : HostProcessEnd;

    /// <summary>始まりを知らないので、実績に数えない（知らせより前に降ろした、ほかの手段で置かれた、もう数えた）。</summary>
    public sealed record StartUnknown : HostProcessEnd;
}

/// <summary>AGV が装置から積み終えたときの、待ち時間の数え方。</summary>
internal abstract record HostPickup
{
    private HostPickup()
    {
    }

    /// <summary>待ち時間の実績に数えた。</summary>
    public sealed record Waited(HostPickupWait Wait) : HostPickup;

    /// <summary>「加工が終わった」を受けていないので、数えない。</summary>
    public sealed record FinishUnknown : HostPickup;
}

/// <summary>加工中のワークの、終わる見込み。</summary>
internal sealed record HostProcessForecast(DeviceSerialNumber Device, WorkId Work, DateTimeOffset StartedAt, DateTimeOffset ExpectedAt);

/// <summary>加工の時間と待ち時間の実績の決まり（docs/domain/host-link.md「コネクテッドの中身」）。副作用のない計算。</summary>
internal static class HostProcessRules
{
    /// <summary>装置ごとに覚える、加工の時間の実績の回数（直近 5 回）。</summary>
    public const int RunsKept = 5;

    /// <summary>見積もるのに要る実績の回数（3 回に足りない装置は、見積もらない）。</summary>
    public const int RunsNeeded = 3;

    /// <summary>直近の実績（<see cref="RunsKept"/> 回まで）の真ん中の値。回数が偶数なら、真ん中の2つの平均。</summary>
    public static HostProcessEstimate Estimate(IReadOnlyList<HostProcessRun> recent)
    {
        ArgumentNullException.ThrowIfNull(recent);
        var durations = recent.TakeLast(RunsKept).Select(r => r.Duration).Order().ToArray();
        if (durations.Length < RunsNeeded)
        {
            return new HostProcessEstimate.NotEnough(durations.Length);
        }

        var middle = durations.Length / 2;
        var typical = durations.Length % 2 == 1 ? durations[middle] : (durations[middle - 1] + durations[middle]) / 2;
        return new HostProcessEstimate.Typical(typical, durations.Length);
    }

    /// <summary>実績を足して、直近の <see cref="RunsKept"/> 回だけを残す（古い順）。</summary>
    public static IReadOnlyList<HostProcessRun> Keep(IReadOnlyList<HostProcessRun> recent, HostProcessRun added)
    {
        ArgumentNullException.ThrowIfNull(recent);
        ArgumentNullException.ThrowIfNull(added);
        return [.. recent.Append(added).TakeLast(RunsKept)];
    }

    /// <summary>待ち時間のまとめ：今日（<paramref name="dayStart"/> から）積み終えた回数と平均、直近の値。</summary>
    public static HostPickupWaitSummary Summarize(IReadOnlyList<HostPickupWait> waits, DateTimeOffset dayStart)
    {
        ArgumentNullException.ThrowIfNull(waits);
        if (waits.Count == 0)
        {
            return HostPickupWaitSummary.None;
        }

        var today = waits.Where(w => w.LoadedAt >= dayStart).Select(w => w.Duration).ToArray();
        var latest = waits.MaxBy(w => w.LoadedAt)!;
        return new HostPickupWaitSummary(
            today.Length,
            today.Length == 0 ? TimeSpan.Zero : new TimeSpan(today.Sum(d => d.Ticks) / today.Length),
            HostLatestPickupWait.Of(latest.Duration, latest.LoadedAt));
    }

    /// <summary>今日の始まり：その時計の地域の、現地時刻の 0 時。</summary>
    public static DateTimeOffset DayStart(DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        var local = TimeZoneInfo.ConvertTime(now, zone);
        return new DateTimeOffset(local.Date, local.Offset);
    }
}

/// <summary>
/// 装置ごとの、加工の様子（いつ始まったか、いつ終わったか）と、時間の実績（加工の時間の直近 5 回、取りに来るまで待った時間）の覚え（コネクテッド）。
/// </summary>
/// <remarks>
/// <para>ロックは持たない。上位との連携の窓口が、ロックの中で使う。</para>
/// <para>
/// 実績は DB に残す（残すのは窓口）。加工の様子（始まりと終わりの時刻）はメモリーにだけ持つので、再起動したら、そのとき加工中だったワークと、
/// 取りに来るのを待っていたワークは、実績に数えない（始まりを知らない加工と同じ）。
/// </para>
/// </remarks>
internal sealed class HostProcessBook
{
    private readonly Dictionary<DeviceSerialNumber, IReadOnlyList<HostProcessRun>> _runs;
    private readonly Dictionary<DeviceSerialNumber, List<HostPickupWait>> _waits;
    private readonly Dictionary<(DeviceSerialNumber Device, WorkId Work), DateTimeOffset> _started = [];
    private readonly Dictionary<(DeviceSerialNumber Device, WorkId Work), DateTimeOffset> _finished = [];

    /// <param name="runs">残してあった、加工の時間の実績。</param>
    /// <param name="waits">残してあった、待ち時間の実績（まとめに要るぶん）。</param>
    public HostProcessBook(IEnumerable<HostProcessRun> runs, IEnumerable<HostPickupWait> waits)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(waits);
        _runs = runs.GroupBy(r => r.Device).ToDictionary(g => g.Key, g => (IReadOnlyList<HostProcessRun>)[.. g.OrderBy(r => r.FinishedAt).TakeLast(HostProcessRules.RunsKept)]);
        _waits = waits.GroupBy(w => w.Device).ToDictionary(g => g.Key, g => g.OrderBy(w => w.LoadedAt).ToList());
    }

    /// <summary>その装置の、覚えている加工の時間の実績（古い順）。</summary>
    public IReadOnlyList<HostProcessRun> RunsOf(DeviceSerialNumber device) => _runs.GetValueOrDefault(device, []);

    /// <summary>その装置の、加工の時間の見積もり。</summary>
    public HostProcessEstimate EstimateOf(DeviceSerialNumber device) => HostProcessRules.Estimate(RunsOf(device));

    /// <summary>AGV が、装置にワークを降ろし終えた（加工の始まり）。前の加工の覚えは捨てる。その装置の見積もりを返す。</summary>
    public HostProcessEstimate Begin(DeviceSerialNumber device, WorkId work, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(work);
        _started[(device, work)] = at;
        _finished.Remove((device, work));
        return EstimateOf(device);
    }

    /// <summary>
    /// 「加工が終わった」を受けた。始まりを知っていれば、実績に数える。終わった時刻を覚える（取りに来るまで待った時間の始まり。重なった知らせでは変えない）。
    /// </summary>
    public HostProcessEnd Finish(DeviceSerialNumber device, WorkId work, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(work);
        _finished.TryAdd((device, work), at);
        if (!_started.Remove((device, work), out var started) || at < started)
        {
            return new HostProcessEnd.StartUnknown();
        }

        var run = new HostProcessRun(device, started, at);
        var kept = HostProcessRules.Keep(RunsOf(device), run);
        _runs[device] = kept;
        return new HostProcessEnd.Measured(run, kept);
    }

    /// <summary>AGV が、装置からワークを積み終えた。「加工が終わった」を受けていれば、待ち時間の実績に数える。</summary>
    public HostPickup PickUp(DeviceSerialNumber device, WorkId work, DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(work);
        _started.Remove((device, work));
        if (!_finished.Remove((device, work), out var finished) || at < finished)
        {
            return new HostPickup.FinishUnknown();
        }

        var wait = new HostPickupWait(device, finished, at);
        if (!_waits.TryGetValue(device, out var waits))
        {
            _waits[device] = waits = [];
        }

        waits.Add(wait);
        return new HostPickup.Waited(wait);
    }

    /// <summary>ワークが、AGV が積む以外で装置を離れた（手直し、取り除いた）。加工の様子を忘れる（実績には数えない）。</summary>
    public void Forget(DeviceSerialNumber device, WorkId work)
    {
        _started.Remove((device, work));
        _finished.Remove((device, work));
    }

    /// <summary>そのワークの加工の始まりを知っていて、まだ「加工が終わった」を受けていないか。</summary>
    public bool IsProcessing(DeviceSerialNumber device, WorkId work) => _started.ContainsKey((device, work));

    /// <summary>加工中（始まりを知っていて、まだ終わっていない）のワークのうち、見積もれる装置のものの、終わる見込み（見込みの早い順）。</summary>
    public IReadOnlyList<HostProcessForecast> Forecasts() =>
    [
        .. _started
            .Select(s => (s.Key.Device, s.Key.Work, StartedAt: s.Value, Estimate: EstimateOf(s.Key.Device)))
            .Where(s => s.Estimate is HostProcessEstimate.Typical)
            .Select(s => new HostProcessForecast(s.Device, s.Work, s.StartedAt, s.StartedAt + ((HostProcessEstimate.Typical)s.Estimate).Duration))
            .OrderBy(f => f.ExpectedAt)
            .ThenBy(f => f.Device.Value, StringComparer.Ordinal)
            .ThenBy(f => f.Work.Value, StringComparer.Ordinal),
    ];

    /// <summary>その装置の、待ち時間のまとめ。</summary>
    public HostPickupWaitSummary WaitsOf(DeviceSerialNumber device, DateTimeOffset dayStart) =>
        HostProcessRules.Summarize(_waits.TryGetValue(device, out var waits) ? waits : [], dayStart);

    /// <summary>覚えている待ち時間の実績の写し（装置ごと。積み終えた順）。</summary>
    public IReadOnlyDictionary<DeviceSerialNumber, IReadOnlyList<HostPickupWait>> Waits() =>
        _waits.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<HostPickupWait>)[.. pair.Value]);

    /// <summary>まとめに要らなくなった古い待ち時間を、メモリーから捨てる（装置ごとの直近の1件は残す。DB の記録は、別に決めた日数だけ残す）。</summary>
    public void Prune(DateTimeOffset before)
    {
        foreach (var waits in _waits.Values.Where(w => w.Count > 0))
        {
            var latest = waits[^1];
            waits.RemoveAll(w => w.LoadedAt < before && !ReferenceEquals(w, latest));
        }
    }
}
