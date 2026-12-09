using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.WorkPlanning.Domain;
using FlowHub.Works.Contracts;

namespace FlowHub.WorkPlanning.Tests;

/// <summary>
/// 運ぶ先と運ぶワークの選び方（docs/domain.md「ワークの搬送の選び方と順番」）のテスト。
/// 「受け入れできる」の知らせ1回で、ワークを1個運ぶ。
/// </summary>
public class WorkTripPlannerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);

    private static readonly WorkDestination Dc1 = WorkDestination.ToDevice(new DeviceSerialNumber("DC0001"));
    private static readonly WorkDestination Dc2 = WorkDestination.ToDevice(new DeviceSerialNumber("DC0002"));
    private static readonly WorkDestination Dc3 = WorkDestination.ToDevice(new DeviceSerialNumber("DC0003"));
    private static readonly WorkDestination Ld1 = WorkDestination.ToLoader(new LoaderSerialNumber("LD0001"));

    private static DateTimeOffset At(int minutes) => T0.AddMinutes(minutes);

    private static WaitingWork Work(
        string id,
        WorkPriority? priority = null,
        int waitingSince = 0,
        int enteredAt = 0,
        params WorkDestination[] candidates) =>
        new(new WorkId(id), priority ?? WorkPriority.None, At(waitingSince), At(enteredAt), candidates.Length == 0 ? [Dc1] : candidates);

    private static DestinationPull Pull(WorkDestination destination, int since = 0) => new(destination, At(since));

    /// <summary>どのワークからも、運ぶ先ごとに決めた距離。決めていなければ行けない。</summary>
    private static Func<WorkId, WorkDestination, TravelDistance> Distances(params (WorkDestination To, int Millimeters)[] distances) =>
        (_, to) => distances.Where(d => d.To == to).Select(d => TravelDistance.Of(d.Millimeters)).FirstOrDefault() ?? TravelDistance.Unreachable;

    [Fact]
    public void 受け入れできる装置のうち移動コストが一番近い装置へ運ぶ()
    {
        var plan = WorkTripPlanner.Plan(
            [Work("W1", candidates: [Dc1, Dc2, Dc3])],
            [Pull(Dc1), Pull(Dc2), Pull(Dc3)],
            Distances((Dc1, 3000), (Dc2, 1000), (Dc3, 2000)));

        var trip = Assert.Single(plan.Trips);
        Assert.Equal(new WorkId("W1"), trip.Work);
        Assert.Equal(Dc2, trip.Destination);
        Assert.Equal(1000, trip.DistanceMillimeters);
        Assert.Empty(plan.Unplanned);
    }

    [Fact]
    public void 移動コストが同じなら先に受け入れできると知らせた装置へ運ぶ()
    {
        var plan = WorkTripPlanner.Plan(
            [Work("W1", candidates: [Dc1, Dc2])],
            [Pull(Dc1, since: 5), Pull(Dc2, since: 3)],
            Distances((Dc1, 1000), (Dc2, 1000)));

        Assert.Equal(Dc2, Assert.Single(plan.Trips).Destination);
    }

    [Fact]
    public void 移動コストも知らせた時刻も同じならシリアルナンバーの順()
    {
        var plan = WorkTripPlanner.Plan(
            [Work("W1", candidates: [Dc2, Dc1])],
            [Pull(Dc2), Pull(Dc1)],
            Distances((Dc1, 1000), (Dc2, 1000)));

        Assert.Equal(Dc1, Assert.Single(plan.Trips).Destination);
    }

    [Fact]
    public void レシピの工程にない装置と受け入れできると知らせていない装置へは運ばない()
    {
        var plan = WorkTripPlanner.Plan(
            [Work("W1", candidates: [Dc1, Dc2])],
            [Pull(Dc3)],
            Distances((Dc1, 1000), (Dc2, 1000), (Dc3, 1000)));

        Assert.Empty(plan.Trips);
        var unplanned = Assert.Single(plan.Unplanned);
        Assert.Equal(new WorkId("W1"), unplanned.Work);
        Assert.Equal(WorkNotPlannedReason.NoDestinationAccepting, unplanned.Reason);
    }

    [Fact]
    public void 行けない装置は選ばず行ける装置へ運ぶ()
    {
        var plan = WorkTripPlanner.Plan(
            [Work("W1", candidates: [Dc1, Dc2])],
            [Pull(Dc1), Pull(Dc2)],
            Distances((Dc2, 9000)));

        Assert.Equal(Dc2, Assert.Single(plan.Trips).Destination);
    }

    [Fact]
    public void 受け入れできる装置がどれも行けなければ運ばずにわけを返す()
    {
        var plan = WorkTripPlanner.Plan(
            [Work("W1", candidates: [Dc1, Dc2])],
            [Pull(Dc1), Pull(Dc2)],
            Distances());

        Assert.Empty(plan.Trips);
        Assert.Equal(WorkNotPlannedReason.DestinationsUnreachable, Assert.Single(plan.Unplanned).Reason);
    }

    [Fact]
    public void 知らせ1回で運ぶのは1個優先度が先のワークから運ぶ()
    {
        var plan = WorkTripPlanner.Plan(
            [Work("W1", WorkPriority.Rank(2)), Work("W2", WorkPriority.Rank(1))],
            [Pull(Dc1)],
            Distances((Dc1, 1000)));

        Assert.Equal(new WorkId("W2"), Assert.Single(plan.Trips).Work);
        var unplanned = Assert.Single(plan.Unplanned);
        Assert.Equal(new WorkId("W1"), unplanned.Work);
        Assert.Equal(WorkNotPlannedReason.NoDestinationAccepting, unplanned.Reason);
    }

    [Fact]
    public void 順位のあるワークは順位なしのワークより先()
    {
        var plan = WorkTripPlanner.Plan(
            [Work("W1", WorkPriority.None, waitingSince: 0), Work("W2", WorkPriority.Rank(9), waitingSince: 5)],
            [Pull(Dc1)],
            Distances((Dc1, 1000)));

        Assert.Equal(new WorkId("W2"), Assert.Single(plan.Trips).Work);
    }

    [Fact]
    public void 優先度が同じなら先に待ち始めたワークから運ぶ()
    {
        var plan = WorkTripPlanner.Plan(
            [Work("W1", WorkPriority.Rank(1), waitingSince: 5, enteredAt: 0), Work("W2", WorkPriority.Rank(1), waitingSince: 3, enteredAt: 1)],
            [Pull(Dc1)],
            Distances((Dc1, 1000)));

        Assert.Equal(new WorkId("W2"), Assert.Single(plan.Trips).Work);
    }

    [Fact]
    public void 待ち始めた時刻も同じなら入庫が早いワークからそれも同じならIDの順()
    {
        var byEntry = WorkTripPlanner.Plan(
            [Work("W1", enteredAt: 2), Work("W2", enteredAt: 1)],
            [Pull(Dc1)],
            Distances((Dc1, 1000)));
        var byId = WorkTripPlanner.Plan(
            [Work("W2"), Work("W1")],
            [Pull(Dc1)],
            Distances((Dc1, 1000)));

        Assert.Equal(new WorkId("W2"), Assert.Single(byEntry.Trips).Work);
        Assert.Equal(new WorkId("W1"), Assert.Single(byId.Trips).Work);
    }

    [Fact]
    public void 先のワークが近い装置を使ったら次のワークは残りの装置へ運ぶ()
    {
        var plan = WorkTripPlanner.Plan(
            [Work("W1", WorkPriority.Rank(1), candidates: [Dc1, Dc2]), Work("W2", WorkPriority.Rank(2), candidates: [Dc1, Dc2])],
            [Pull(Dc1), Pull(Dc2)],
            Distances((Dc1, 1000), (Dc2, 2000)));

        Assert.Equal(
            [(new WorkId("W1"), Dc1), (new WorkId("W2"), Dc2)],
            plan.Trips.Select(t => (t.Work, t.Destination)));
    }

    [Fact]
    public void ワークの優先度を搬送の優先度にする()
    {
        var plan = WorkTripPlanner.Plan(
            [Work("W1", WorkPriority.Rank(3), candidates: [Dc1]), Work("W2", WorkPriority.None, candidates: [Dc2])],
            [Pull(Dc1), Pull(Dc2)],
            Distances((Dc1, 1000), (Dc2, 1000)));

        Assert.Equal(TransportPriority.Rank(3), plan.Trips.Single(t => t.Work == new WorkId("W1")).Priority);
        Assert.Equal(TransportPriority.Unranked, plan.Trips.Single(t => t.Work == new WorkId("W2")).Priority);
    }

    [Theory]
    [InlineData(3, 5, 3)] // ワークが先に待ち始めた
    [InlineData(5, 3, 3)] // 運ぶ先が先に知らせた
    public void 必要時刻はワークが待ち始めた時刻と運ぶ先が知らせた時刻の早いほう(int waitingSince, int pulledAt, int neededBy)
    {
        var plan = WorkTripPlanner.Plan(
            [Work("W1", waitingSince: waitingSince)],
            [Pull(Dc1, since: pulledAt)],
            Distances((Dc1, 1000)));

        Assert.Equal(At(neededBy), Assert.Single(plan.Trips).NeededBy);
    }

    [Fact]
    public void 出庫はローダーの出庫を受け入れできるの知らせで運ぶ()
    {
        var plan = WorkTripPlanner.Plan(
            [Work("W1", candidates: [Ld1])],
            [Pull(Ld1)],
            Distances((Ld1, 4000)));

        Assert.Equal(Ld1, Assert.Single(plan.Trips).Destination);
    }

    [Fact]
    public void 同じ運ぶ先の知らせを2つ渡すのは呼び出し側の誤り()
    {
        Assert.Throws<ArgumentException>(() => WorkTripPlanner.Plan([Work("W1")], [Pull(Dc1), Pull(Dc1, since: 1)], Distances((Dc1, 1000))));
    }

    [Fact]
    public void 同じワークを2つ渡すのは呼び出し側の誤り()
    {
        Assert.Throws<ArgumentException>(() => WorkTripPlanner.Plan([Work("W1"), Work("W1")], [Pull(Dc1)], Distances((Dc1, 1000))));
    }

    [Fact]
    public void 運ぶ先の候補のないワークは作れない()
    {
        Assert.Throws<ArgumentException>(() => new WaitingWork(new WorkId("W1"), WorkPriority.None, T0, T0, []));
    }
}
