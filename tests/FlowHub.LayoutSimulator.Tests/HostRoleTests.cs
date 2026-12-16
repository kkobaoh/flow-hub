namespace FlowHub.LayoutSimulator.Tests;

/// <summary>
/// 上位の役（モードを比べるシミュレーションの中の、上位システムの代わり）が、搬送を頼む決まり。
/// 決まりは、シミュレーションの前提で、製品の仕様ではない（tools/FlowHub.LayoutSimulator/README.md「上位の役の決まり」）。
/// </summary>
public sealed class HostRoleTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>工程1は AA0001 か AA0002、工程2は BB0001。</summary>
    private static readonly string[][] Steps = [["AA0001", "AA0002"], ["BB0001"]];

    private static DateTimeOffset At(double seconds) => T0 + TimeSpan.FromSeconds(seconds);

    private static HostRole Smart(double delaySeconds = 0) => new(new HostRoleSettings(TimeSpan.FromSeconds(delaySeconds), checksVacancy: true), Steps);

    private static HostRole Naive(double delaySeconds = 0) => new(new HostRoleSettings(TimeSpan.FromSeconds(delaySeconds), checksVacancy: false), Steps);

    private static HostOrder Order(int number, string work, HostSpot source, HostSpot destination) => new($"H-{number:D6}", work, source, destination);

    private static HostSpot.Loader Loader(string serial) => new HostSpot.Loader(serial);

    private static HostSpot.Device Device(string serial) => new HostSpot.Device(serial);

    [Fact]
    public void 入庫したら最初の工程の番号の小さい装置へ運ぶ頼みを出す()
    {
        var host = Smart();

        host.Entered(At(0), "W-1", "LD0001");

        Assert.Equal([Order(1, "W-1", Loader("LD0001"), Device("AA0001"))], host.Take(At(0)));
        Assert.Empty(host.Take(At(0))); // 同じ頼みを、2回は出さない
    }

    [Fact]
    public void 加工が終わったら次の工程の装置へ最後の工程ならもとのローダーへ運ぶ頼みを出す()
    {
        var host = Smart();
        host.Entered(At(0), "W-1", "LD0001");
        host.Take(At(0));

        host.Finished(At(600), "AA0001", "W-1");
        var second = host.Take(At(600));
        host.Finished(At(1200), "BB0001", "W-1");
        var last = host.Take(At(1200));

        Assert.Equal([Order(2, "W-1", Device("AA0001"), Device("BB0001"))], second);
        Assert.Equal([Order(3, "W-1", Device("BB0001"), Loader("LD0001"))], last);
    }

    [Fact]
    public void 知らせを受けてから反応の遅れがたつまでは頼みを出さない()
    {
        var host = Smart(delaySeconds: 30);

        host.Entered(At(0), "W-1", "LD0001");

        Assert.Empty(host.Take(At(29)));
        Assert.Equal(At(30), host.NextDue(At(29)));
        Assert.Single(host.Take(At(30)));
        Assert.Null(host.NextDue(At(30)));
    }

    [Fact]
    public void 賢い上位は空いている装置がなければ頼まずに待ち装置からワークが運び出されたら反応の遅れのあとに頼む()
    {
        var host = Smart(delaySeconds: 5);
        host.Entered(At(0), "W-1", "LD0001");
        host.Entered(At(0), "W-2", "LD0001");
        host.Entered(At(0), "W-3", "LD0001");

        // 2台の装置が空いているので、2個までは頼む。3個めは、空くのを待つ
        var first = host.Take(At(5));
        Assert.Equal([Order(1, "W-1", Loader("LD0001"), Device("AA0001")), Order(2, "W-2", Loader("LD0001"), Device("AA0002"))], first);
        Assert.Empty(host.Take(At(100)));

        // 加工が終わっても、ワークが装置の上にあるあいだは、空いていない
        host.Finished(At(600), "AA0002", "W-2");
        Assert.Equal([Order(3, "W-2", Device("AA0002"), Device("BB0001"))], host.Take(At(605)));
        Assert.Empty(host.Take(At(700)));

        // AGV が W-2 を積み終えた（装置が空いた）と知ってから、反応の遅れのあとに、3個めを頼む
        host.PickedUp(At(700), "AA0002");
        Assert.Empty(host.Take(At(704)));
        Assert.Equal(At(705), host.NextDue(At(704)));
        Assert.Equal([Order(4, "W-3", Loader("LD0001"), Device("AA0002"))], host.Take(At(705)));
    }

    [Fact]
    public void 賢い上位は待っているワークを知らせの早い順に頼む()
    {
        var host = Smart();
        host.Entered(At(0), "W-1", "LD0001");
        host.Entered(At(1), "W-2", "LD0001");
        host.Entered(At(2), "W-4", "LD0001");
        host.Entered(At(3), "W-3", "LD0001");
        host.Take(At(3));

        host.PickedUp(At(10), "AA0001");

        Assert.Equal("W-4", Assert.Single(host.Take(At(10))).Work); // 先に入庫した W-4 が先
    }

    [Fact]
    public void 素朴な上位は装置が空いているかを見ずに頼み同じ工程の装置を順番に回す()
    {
        var host = Naive();
        host.Entered(At(0), "W-1", "LD0001");
        host.Entered(At(0), "W-2", "LD0001");
        host.Entered(At(0), "W-3", "LD0001");

        var orders = host.Take(At(0));

        Assert.Equal(
            [
                Order(1, "W-1", Loader("LD0001"), Device("AA0001")),
                Order(2, "W-2", Loader("LD0001"), Device("AA0002")),
                Order(3, "W-3", Loader("LD0001"), Device("AA0001")), // AA0001 に W-1 がいても、頼む
            ],
            orders);
    }

    [Fact]
    public void ローダーへ運ぶ頼みは賢い上位でも待たせない()
    {
        var host = new HostRole(new HostRoleSettings(TimeSpan.Zero, checksVacancy: true), [["AA0001"]]);
        host.Entered(At(0), "W-1", "LD0001");
        host.Take(At(0));

        host.Finished(At(60), "AA0001", "W-1");

        Assert.Equal([Order(2, "W-1", Device("AA0001"), Loader("LD0001"))], host.Take(At(60)));
    }

    [Fact]
    public void 知らないワークの知らせと工程のない決まりは契約違反にする()
    {
        var host = Smart();

        Assert.Throws<InvalidOperationException>(() => host.Finished(At(0), "AA0001", "W-9"));
        Assert.Throws<ArgumentException>(() => new HostRole(new HostRoleSettings(TimeSpan.Zero, true), []));
        Assert.Throws<ArgumentException>(() => new HostRole(new HostRoleSettings(TimeSpan.Zero, true), [[]]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostRoleSettings(TimeSpan.FromSeconds(-1), true));
    }
}
