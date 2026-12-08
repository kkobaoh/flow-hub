using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.WorkPlanning.Domain;

/// <summary>ワークを運ぶ先（装置か、ローダー）。</summary>
internal abstract record WorkDestination
{
    private protected WorkDestination()
    {
    }

    /// <summary>シリアルナンバー（同じ条件のときの並べ順に使う）。</summary>
    public abstract string SerialNumber { get; }

    public static WorkDestination ToDevice(DeviceSerialNumber device) => new DeviceDestination(device);

    public static WorkDestination ToLoader(LoaderSerialNumber loader) => new LoaderDestination(loader);
}

/// <summary>装置へ（レシピの次の工程）。</summary>
internal sealed record DeviceDestination : WorkDestination
{
    internal DeviceDestination(DeviceSerialNumber device)
    {
        ArgumentNullException.ThrowIfNull(device);
        Device = device;
    }

    public DeviceSerialNumber Device { get; }

    public override string SerialNumber => Device.Value;
}

/// <summary>ローダーへ（出庫。入庫したローダーへ戻す）。</summary>
internal sealed record LoaderDestination : WorkDestination
{
    internal LoaderDestination(LoaderSerialNumber loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        Loader = loader;
    }

    public LoaderSerialNumber Loader { get; }

    public override string SerialNumber => Loader.Value;
}

/// <summary>
/// 運ぶ先の「受け入れできる」（ローダーでは「出庫を受け入れできる」）の知らせ。知らせ1回で、ワークを1個運ぶ（2026-12-09 に決定）。
/// </summary>
/// <param name="Since">知らせを受けた時刻。</param>
internal sealed record DestinationPull(WorkDestination Destination, DateTimeOffset Since);

/// <summary>運ばれるのを待っているワーク（いまいる場所の知らせがそろい、まだ搬送を頼んでいないもの）。</summary>
internal sealed record WaitingWork
{
    /// <param name="waitingSince">待ち始めた時刻（指定が済んだ、または前の工程の加工が終わった時刻）。</param>
    /// <param name="enteredAt">入庫した時刻。</param>
    /// <param name="candidates">運ぶ先の候補（レシピの次の工程の装置、または入庫したローダー）。1つ以上。</param>
    /// <exception cref="ArgumentException">運ぶ先の候補がないか、同じ候補が重なっているとき。</exception>
    public WaitingWork(WorkId work, WorkPriority priority, DateTimeOffset waitingSince, DateTimeOffset enteredAt, IReadOnlyList<WorkDestination> candidates)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(priority);
        ArgumentNullException.ThrowIfNull(candidates);
        if (candidates.Count == 0)
        {
            throw new ArgumentException("運ぶ先の候補が要ります。", nameof(candidates));
        }

        if (candidates.Distinct().Count() != candidates.Count)
        {
            throw new ArgumentException("運ぶ先の候補が重なっています。", nameof(candidates));
        }

        Work = work;
        Priority = priority;
        WaitingSince = waitingSince;
        EnteredAt = enteredAt;
        Candidates = [.. candidates];
    }

    public WorkId Work { get; }

    public WorkPriority Priority { get; }

    public DateTimeOffset WaitingSince { get; }

    public DateTimeOffset EnteredAt { get; }

    public IReadOnlyList<WorkDestination> Candidates { get; }
}

/// <summary>頼む搬送（選んだ理由の距離と、知らせた時刻を添える。基本の原則5）。</summary>
/// <param name="DistanceMillimeters">ワークのいる場所から運ぶ先までの距離（選んだ理由）。</param>
/// <param name="PulledAt">運ぶ先が受け入れできると知らせた時刻（選んだ理由）。</param>
internal sealed record PlannedWorkTrip(
    WorkId Work,
    WorkDestination Destination,
    TransportPriority Priority,
    DateTimeOffset NeededBy,
    int DistanceMillimeters,
    DateTimeOffset PulledAt);

/// <summary>運ばなかったわけ。</summary>
internal enum WorkNotPlannedReason
{
    /// <summary>運ぶ先の候補に、受け入れできる（まだ使っていない知らせのある）ものがない。</summary>
    NoDestinationAccepting,

    /// <summary>受け入れできる運ぶ先はあるが、どれも行けない。</summary>
    DestinationsUnreachable,
}

/// <summary>運ばなかったワークと、そのわけ。</summary>
internal sealed record UnplannedWork(WorkId Work, WorkNotPlannedReason Reason);

/// <summary>選んだ結果（頼む搬送と、運ばなかったワーク）。</summary>
internal sealed record WorkTripPlan(IReadOnlyList<PlannedWorkTrip> Trips, IReadOnlyList<UnplannedWork> Unplanned);

/// <summary>
/// 運ぶ先と運ぶワークを選ぶ（docs/domain.md「ワークの搬送の選び方と順番」）。副作用のない計算。
/// ワークを順（優先度 → 待ち始めた時刻 → 入庫した時刻 → ID）に並べ、先のワークから、
/// 受け入れできる候補のうち一番近いもの（同じなら先に知らせたもの、それも同じならシリアルナンバーの順）を選ぶ。
/// 知らせ1回で、ワークを1個運ぶ。
/// </summary>
internal static class WorkTripPlanner
{
    /// <param name="distance">ワークのいる場所から運ぶ先までの距離（呼び出す側が先に見積もって渡す）。</param>
    /// <exception cref="ArgumentException">同じワーク、または同じ運ぶ先の知らせが重なっているとき。</exception>
    public static WorkTripPlan Plan(
        IReadOnlyList<WaitingWork> works,
        IReadOnlyList<DestinationPull> pulls,
        Func<WorkId, WorkDestination, TravelDistance> distance)
    {
        ArgumentNullException.ThrowIfNull(works);
        ArgumentNullException.ThrowIfNull(pulls);
        ArgumentNullException.ThrowIfNull(distance);
        if (works.Select(w => w.Work).Distinct().Count() != works.Count)
        {
            throw new ArgumentException("同じワークが重なっています。", nameof(works));
        }

        if (pulls.Select(p => p.Destination).Distinct().Count() != pulls.Count)
        {
            throw new ArgumentException("同じ運ぶ先の知らせが重なっています（知らせは、運ぶ先ごとに1つまで）。", nameof(pulls));
        }

        var open = pulls.ToDictionary(p => p.Destination, p => p.Since);
        var trips = new List<PlannedWorkTrip>();
        var unplanned = new List<UnplannedWork>();
        foreach (var work in works.OrderBy(w => w, WaitingWorkOrder.Instance))
        {
            var accepting = work.Candidates.Where(open.ContainsKey).ToList();
            if (accepting.Count == 0)
            {
                unplanned.Add(new UnplannedWork(work.Work, WorkNotPlannedReason.NoDestinationAccepting));
                continue;
            }

            var reachable = accepting
                .Select(d => (Destination: d, Since: open[d], Distance: distance(work.Work, d)))
                .Where(c => c.Distance is ReachableDistance)
                .Select(c => (c.Destination, c.Since, Millimeters: ((ReachableDistance)c.Distance).Millimeters))
                .OrderBy(c => c.Millimeters)
                .ThenBy(c => c.Since)
                .ThenBy(c => c.Destination.SerialNumber, StringComparer.Ordinal)
                .ToList();
            if (reachable.Count == 0)
            {
                unplanned.Add(new UnplannedWork(work.Work, WorkNotPlannedReason.DestinationsUnreachable));
                continue;
            }

            var chosen = reachable[0];
            open.Remove(chosen.Destination);
            trips.Add(new PlannedWorkTrip(
                work.Work,
                chosen.Destination,
                TransportPriorityOf(work.Priority),
                work.WaitingSince <= chosen.Since ? work.WaitingSince : chosen.Since,
                chosen.Millimeters,
                chosen.Since));
        }

        return new WorkTripPlan(trips, unplanned);
    }

    /// <summary>ワークの優先度を、搬送の優先度にする（順位はそのまま、順位なしは順位なし）。</summary>
    public static TransportPriority TransportPriorityOf(WorkPriority priority) => priority switch
    {
        RankedPriority ranked => TransportPriority.Rank(ranked.Order),
        UnrankedPriority => TransportPriority.Unranked,
        _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, "知らない優先度です。"),
    };

    /// <summary>運ぶワークの順：優先度（順位 → 順位なし）→ 待ち始めた時刻 → 入庫した時刻 → ID。</summary>
    private sealed class WaitingWorkOrder : IComparer<WaitingWork>
    {
        public static WaitingWorkOrder Instance { get; } = new();

        public int Compare(WaitingWork? x, WaitingWork? y)
        {
            ArgumentNullException.ThrowIfNull(x);
            ArgumentNullException.ThrowIfNull(y);
            var byPriority = RankOf(x.Priority).CompareTo(RankOf(y.Priority));
            if (byPriority != 0)
            {
                return byPriority;
            }

            var byWaiting = x.WaitingSince.CompareTo(y.WaitingSince);
            if (byWaiting != 0)
            {
                return byWaiting;
            }

            var byEntry = x.EnteredAt.CompareTo(y.EnteredAt);
            return byEntry != 0 ? byEntry : string.CompareOrdinal(x.Work.Value, y.Work.Value);
        }

        private static int RankOf(WorkPriority priority) => priority switch
        {
            RankedPriority ranked => ranked.Order,
            UnrankedPriority => int.MaxValue,
            _ => throw new ArgumentOutOfRangeException(nameof(priority), priority, "知らない優先度です。"),
        };
    }
}
