using FlowHub.Dispatching.Contracts;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>モードを比べるシミュレーションの中の、ワークの装置とローダーの動き（システムなしに、知らせる先を記録して試す）。</summary>
public sealed class WorkFloorTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly HostSpot.Device Aa1 = new("AA0001");
    private static readonly HostSpot.Loader Ld1 = new("LD0001");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static DateTimeOffset At(double seconds) => T0 + TimeSpan.FromSeconds(seconds);

    /// <summary>入庫は 10分ごと（ばらつきなし）、加工は 5分（ばらつきなし）、取り出しは 1分、受け渡しは 5秒。装置 AA0001（持てる数 1）、ローダー LD0001（置ける数 2）。</summary>
    private static (WorkFloor Floor, RecordingLinks Links, HostRole Host, ModeMetrics Metrics) Create(double spreadMinutes = 0, int seed = 1)
    {
        var works = new WorkDemandSettings
        {
            Entry = new TimeSpread { Minutes = 10 },
            Processing = new TimeSpread { Minutes = 5, SpreadMinutes = spreadMinutes },
            TakeOut = new TimeSpread { Minutes = 1 },
            Designations = [new WorkDesignationSetting { Recipe = "R", Size = "S" }],
        };
        var settings = new FloorSettings(
            TimeSpan.FromSeconds(5), works, seed, new Dictionary<string, int> { ["AA0001"] = 1 }, new Dictionary<string, int> { ["LD0001"] = 2 });
        var host = new HostRole(new HostRoleSettings(TimeSpan.Zero, checksVacancy: false), [["AA0001"]]);
        var metrics = new ModeMetrics(T0, T0, ["AA0001"]);
        var floor = new WorkFloor(settings, host, metrics, T0);
        var links = new RecordingLinks();
        floor.Connect(links);
        return (floor, links, host, metrics);
    }

    [Fact]
    public async Task 入庫の間隔がたったら入庫を知らせ上位の役が最初の頼みを出し置ける数がいっぱいなら空くまで入庫しない()
    {
        var (floor, links, host, _) = Create();
        Assert.Equal(At(600), floor.NextDue(T0));
        Assert.False(await floor.StepAsync(At(599), Token));

        Assert.True(await floor.StepAsync(At(600), Token));
        Assert.True(await floor.StepAsync(At(1200), Token));
        Assert.False(await floor.StepAsync(At(1800), Token)); // 2個が運ばれるのを待っていて、置ける数（2）に空きがない

        Assert.Equal(["入庫 LD0001 W-000001", "入庫 LD0001 W-000002"], links.Calls);
        Assert.Equal(2, floor.Entered);
        Assert.Equal(["W-000001", "W-000002"], host.Take(At(1800)).Select(o => o.Work));

        // 1個が運び出されたら、空きができて、すぐ入庫する
        floor.Grant(Ld1, new TransportId(1), TransferSide.Load, "W-000001");
        Assert.True(await floor.StepAsync(At(1800), Token));
        Assert.True(await floor.StepAsync(At(1805), Token));
        Assert.Equal(["完了 1 Load W-000001", "入庫 LD0001 W-000003"], links.Calls.Skip(2));
    }

    [Fact]
    public async Task 装置に降ろし終えたら加工を始め加工の時間のあとに終わりを知らせ積み終えたら受け入れできると知らせる()
    {
        var (floor, links, host, metrics) = Create();
        await floor.StepAsync(At(600), Token);
        host.Take(At(600));
        links.Calls.Clear();

        floor.Grant(Aa1, new TransportId(2), TransferSide.Unload, "W-000001");
        await floor.StepAsync(At(700), Token);
        Assert.Equal(At(705), floor.NextDue(At(700))); // 受け渡しは 5秒
        await floor.StepAsync(At(705), Token);
        Assert.Equal(At(1005), floor.NextDue(At(705))); // 加工は 5分
        await floor.StepAsync(At(1005), Token);

        Assert.Equal(["完了 2 Unload W-000001", "加工が終わった AA0001 W-000001"], links.Calls);
        Assert.Equal([new HostOrder("H-000002", "W-000001", Aa1, Ld1)], host.Take(At(1005))); // 上位の役も、加工の終わりを聞く

        floor.Grant(Aa1, new TransportId(3), TransferSide.Load, "W-000001");
        await floor.StepAsync(At(1100), Token);
        await floor.StepAsync(At(1105), Token);
        floor.Grant(Ld1, new TransportId(3), TransferSide.Unload, "W-000001");
        await floor.StepAsync(At(1150), Token);
        await floor.StepAsync(At(1155), Token);
        await floor.StepAsync(At(1215), Token); // 取り出しは 1分

        Assert.Equal(["完了 3 Load W-000001", "受け入れできる AA0001", "完了 3 Unload W-000001", "取り出された LD0001 W-000001"], links.Calls.Skip(2).Where(c => !c.StartsWith("入庫", StringComparison.Ordinal)));
        var report = metrics.Finish(At(1300));
        Assert.Equal(new WaitStats(1, TimeSpan.FromSeconds(100), TimeSpan.FromSeconds(100), TimeSpan.FromSeconds(100)), report.PickupWait); // 1005 → 1105
        Assert.Equal(1, report.Shipped);
    }

    [Fact]
    public async Task いっぱいの装置は降ろす受け渡しを始めず運び出されて空いたら待たせた順に始める()
    {
        var (floor, links, _, _) = Create();
        await floor.StepAsync(At(600), Token);
        await floor.StepAsync(At(1200), Token);
        floor.Grant(Aa1, new TransportId(1), TransferSide.Unload, "W-000001");
        await floor.StepAsync(At(1300), Token);
        await floor.StepAsync(At(1305), Token);
        links.Calls.Clear();

        // 2個めを降ろす許可が来ても、装置に 1個めがいるあいだは、受け渡しを始めない
        floor.Grant(Aa1, new TransportId(2), TransferSide.Unload, "W-000002");
        await floor.StepAsync(At(1400), Token);
        await floor.StepAsync(At(1500), Token);
        Assert.DoesNotContain(links.Calls, c => c.StartsWith("完了", StringComparison.Ordinal));

        // 1個めが運び出されたら、受け渡しの時間のあとに、2個めを降ろし終える
        await floor.StepAsync(At(1605), Token); // 1個めの加工が終わる（1305 ＋ 5分）
        floor.Grant(Aa1, new TransportId(3), TransferSide.Load, "W-000001");
        await floor.StepAsync(At(1700), Token);
        await floor.StepAsync(At(1705), Token);
        Assert.Equal(At(1710), floor.NextDue(At(1705)));
        await floor.StepAsync(At(1710), Token);

        Assert.Equal(
            ["加工が終わった AA0001 W-000001", "完了 3 Load W-000001", "受け入れできる AA0001", "完了 2 Unload W-000002"],
            links.Calls.Where(c => !c.StartsWith("入庫", StringComparison.Ordinal)));
    }

    [Fact]
    public void 加工の時間は種とワークの通し番号と工程の番号だけで決まり決まりの幅に入る()
    {
        var (first, _, _, _) = Create(spreadMinutes: 2, seed: 7);
        var (second, _, _, _) = Create(spreadMinutes: 2, seed: 7);
        var (other, _, _, _) = Create(spreadMinutes: 2, seed: 8);

        var times = Enumerable.Range(1, 50).Select(ordinal => first.ProcessingTime("AA0001", ordinal, 0)).ToArray();

        Assert.Equal(times, Enumerable.Range(1, 50).Select(ordinal => second.ProcessingTime("AA0001", ordinal, 0)));
        Assert.NotEqual(times, Enumerable.Range(1, 50).Select(ordinal => other.ProcessingTime("AA0001", ordinal, 0)));
        Assert.NotEqual(times, Enumerable.Range(1, 50).Select(ordinal => first.ProcessingTime("AA0001", ordinal, 1)));
        Assert.All(times, time => Assert.InRange(time, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(7)));
        Assert.True(times.Distinct().Count() > 40);
    }

    private sealed class RecordingLinks : IFloorLinks
    {
        public List<string> Calls { get; } = [];

        public Task TransferCompletedAsync(TransportId transport, TransferSide side, string work, CancellationToken cancellationToken) => Record($"完了 {transport} {side} {work}");

        public Task DeviceAcceptingAsync(string device, CancellationToken cancellationToken) => Record($"受け入れできる {device}");

        public Task ProcessingFinishedAsync(string device, string work, CancellationToken cancellationToken) => Record($"加工が終わった {device} {work}");

        public Task EnteredAsync(string loader, string work, CancellationToken cancellationToken) => Record($"入庫 {loader} {work}");

        public Task TakenOutAsync(string loader, string work, CancellationToken cancellationToken) => Record($"取り出された {loader} {work}");

        private Task Record(string call)
        {
            Calls.Add(call);
            return Task.CompletedTask;
        }
    }
}
