using FlowHub.PathPlanning.Domain;

namespace FlowHub.PathPlanning.Tests;

/// <summary>
/// ノードの「空いている時間帯」の求め方のテスト（使う時間帯は [Start, End)）。
/// </summary>
public class OccupancyTests
{
    private const long Forever = Occupancy.Forever;

    private static Occupancy Reserved(params Reservation[] reservations)
    {
        var occupancy = new Occupancy();
        foreach (var reservation in reservations)
        {
            occupancy.Reserve("A", reservation);
        }

        return occupancy;
    }

    private static Reservation By(string owner, long start, long end, bool provisional = false) => new(owner, start, end, provisional);

    [Fact]
    public void だれも使わないノードはずっと空いている()
    {
        Assert.Equal([(0L, Forever)], new Occupancy().FreeIntervals("A", ignoreProvisional: false));
    }

    [Fact]
    public void 使う時間帯の前とあいだとあとが空いている()
    {
        var occupancy = Reserved(By("AG0002", 50, 60), By("AG0001", 10, 20)); // 予約した順によらず、開始の順に見る

        Assert.Equal([(0L, 10L), (20L, 50L), (60L, Forever)], occupancy.FreeIntervals("A", ignoreProvisional: false));
    }

    [Fact]
    public void 時刻0から使われていれば使い終わってから空く()
    {
        Assert.Equal([(10L, Forever)], Reserved(By("AG0001", 0, 10)).FreeIntervals("A", ignoreProvisional: false));
    }

    [Fact]
    public void 重なっている時間帯はまとめて使われているとみなす()
    {
        var occupancy = Reserved(By("AG0001", 10, 30), By("AG0002", 20, 40));

        Assert.Equal([(0L, 10L), (40L, Forever)], occupancy.FreeIntervals("A", ignoreProvisional: false));
    }

    [Fact]
    public void 長い時間帯にすっぽり入る時間帯があっても空きは長いほうの終わりから()
    {
        var occupancy = Reserved(By("AG0001", 10, 50), By("AG0002", 20, 30));

        Assert.Equal([(0L, 10L), (50L, Forever)], occupancy.FreeIntervals("A", ignoreProvisional: false));
    }

    [Fact]
    public void ちょうど接している時間帯のあいだに空きはない()
    {
        var occupancy = Reserved(By("AG0001", 10, 20), By("AG0002", 20, 30));

        Assert.Equal([(0L, 10L), (30L, Forever)], occupancy.FreeIntervals("A", ignoreProvisional: false));
    }

    [Fact]
    public void ずっと使うAGVがいればそのあとは空かない()
    {
        var occupancy = Reserved(By("AG0001", 10, Forever), By("AG0002", 20, 30));

        Assert.Equal([(0L, 10L)], occupancy.FreeIntervals("A", ignoreProvisional: false));
    }

    [Fact]
    public void 時刻0からずっと使われていれば空きはない()
    {
        Assert.Empty(Reserved(By("AG0001", 0, Forever)).FreeIntervals("A", ignoreProvisional: false));
    }

    [Fact]
    public void 仮の予約は無視するときだけないものとして求める()
    {
        var occupancy = Reserved(By("AG0001", 10, 20), By("AG0002", 0, Forever, provisional: true));

        Assert.Empty(occupancy.FreeIntervals("A", ignoreProvisional: false));
        Assert.Equal([(0L, 10L), (20L, Forever)], occupancy.FreeIntervals("A", ignoreProvisional: true));
    }

    [Fact]
    public void 仮の予約を外すとそのAGVの仮の予約だけがなくなる()
    {
        var occupancy = Reserved(By("AG0001", 10, 20), By("AG0001", 30, Forever, provisional: true), By("AG0002", 40, Forever, provisional: true));

        occupancy.RemoveProvisional("AG0001");

        Assert.Equal([(0L, 10L), (20L, 40L)], occupancy.FreeIntervals("A", ignoreProvisional: false));
    }

    [Fact]
    public void ほかのノードの予約は関わらない()
    {
        var occupancy = Reserved(By("AG0001", 10, 20));

        Assert.Equal([(0L, Forever)], occupancy.FreeIntervals("B", ignoreProvisional: false));
    }

    [Fact]
    public void 空きを求めたあとに予約を足したり外したりしたら求め直す()
    {
        var occupancy = Reserved(By("AG0001", 10, 20));
        occupancy.FreeIntervals("A", ignoreProvisional: false);
        occupancy.FreeIntervals("A", ignoreProvisional: true);

        occupancy.Reserve("A", By("AG0002", 30, Forever, provisional: true));
        Assert.Equal([(0L, 10L), (20L, 30L)], occupancy.FreeIntervals("A", ignoreProvisional: false));
        Assert.Equal([(0L, 10L), (20L, Forever)], occupancy.FreeIntervals("A", ignoreProvisional: true));

        occupancy.RemoveProvisional("AG0002");
        Assert.Equal([(0L, 10L), (20L, Forever)], occupancy.FreeIntervals("A", ignoreProvisional: false));
    }
}
