using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>長時間の負荷試験で、現場が固まったか（搬送が届かなくなったか）の見張りのテスト。</summary>
public sealed class StallWatchTests
{
    private readonly StallWatch _watch = new();

    [Fact]
    public void 搬送が残っているのに二時間届かなければ固まったとみなす()
    {
        _watch.Observe(Minutes(0), remaining: 3, []);
        _watch.Observe(Minutes(119), remaining: 3, []);
        Assert.IsType<NotStalled>(_watch.Result);

        _watch.Observe(Minutes(120), remaining: 3, []);
        var stalled = Assert.IsType<Stalled>(_watch.Result);
        Assert.Contains("2時間", stalled.Reason, StringComparison.Ordinal);
        Assert.Contains("残り 3件", stalled.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void 届いたら数え直す()
    {
        _watch.Observe(Minutes(0), remaining: 3, []);
        _watch.Delivered(Minutes(60));
        _watch.Observe(Minutes(179), remaining: 3, []);
        Assert.IsType<NotStalled>(_watch.Result);

        _watch.Observe(Minutes(180), remaining: 3, []);
        Assert.IsType<Stalled>(_watch.Result);
    }

    [Fact]
    public void 搬送が残っていない時間は数えない()
    {
        _watch.Observe(Minutes(0), remaining: 0, []);
        _watch.Observe(Minutes(300), remaining: 0, []);
        _watch.Observe(Minutes(301), remaining: 1, []);
        _watch.Observe(Minutes(419), remaining: 1, []);

        Assert.IsType<NotStalled>(_watch.Result);
    }

    [Fact]
    public void 動かせなくなったAGVを初めて見た時刻と様子を覚える()
    {
        _watch.Observe(Minutes(0), remaining: 1, [Agv("AG0001", AgvState.Moving, 50), Agv("AG0002", AgvState.Idle, 10)]);
        _watch.Observe(Minutes(90), remaining: 1, [Agv("AG0001", AgvState.EmergencyStopped, 0), Agv("AG0002", AgvState.Idle, 10)]);
        _watch.Observe(Minutes(120), remaining: 1, [Agv("AG0001", AgvState.EmergencyStopped, 0), Agv("AG0002", AgvState.Idle, 10)]);

        Assert.Equal("AG0001（1.5時間から緊急停止中、パネル P1、充電残量 0%）", Assert.Single(_watch.StoppedAgvs));
        Assert.Contains(_watch.StoppedAgvs[0], Assert.IsType<Stalled>(_watch.Result).Reason, StringComparison.Ordinal);
    }

    private static TimeSpan Minutes(int minutes) => TimeSpan.FromMinutes(minutes);

    private static AgvView Agv(string id, AgvState state, int battery) =>
        new(new AgvSerialNumber(id), new KnownAgvPosition(new PanelId("P1"), new Heading(0)), state, CarrierRaised: true, CumulativeDistanceMm: 0)
        {
            Battery = BatteryLevel.Of(battery),
        };
}
