using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 通信が切れているおそれのテスト（docs/domain/traffic.md「AGV との通信」。2026-12-10 に決定。D2）。
/// AGV ごとに最後に GET か通知が来た時刻を覚え、決めた時間来なければ、画面に1回知らせ、新しい搬送の割り当ての候補から外す。
/// 予約と今の搬送は、そのまま。また来たら、候補に戻す。
/// </summary>
/// <remarks>十字路：N →(180度) M →(180度) S と、E →(270度) M →(270度) W が、M で交わる。</remarks>
public class ContactLossTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly CancellationToken None = CancellationToken.None;

    private static (TrafficService Service, RecordingPublisher Events, FakeTimeProvider Time) Create(TimeSpan? lossAfter = null)
    {
        var events = new RecordingPublisher();
        var time = TrafficFactory.Clock();
        var planning = lossAfter is { } after ? new TrafficPlanningOptions { ContactLossAfter = after } : new TrafficPlanningOptions();
        return (TrafficFactory.Create(TrafficFactory.Crossroads(), events, time, planning: planning), events, time);
    }

    private static async Task AdvanceAsync(TrafficService service, FakeTimeProvider time, TimeSpan by)
    {
        time.Advance(by);
        await service.WhenTimersIdleAsync();
    }

    [Fact]
    public async Task 最後に来てから既定の60秒来なければ通信が切れているおそれとして1回知らせる()
    {
        var (service, events, time) = Create();
        using var _ = service;
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180)); // GET と通知が来た

        await AdvanceAsync(service, time, TimeSpan.FromSeconds(59));
        Assert.Empty(events.Published.OfType<AgvContactLost>());
        Assert.False(service.GetAgv(Agv1).ContactMaybeLost);

        await AdvanceAsync(service, time, TimeSpan.FromSeconds(1));
        var lost = Assert.Single(events.Published.OfType<AgvContactLost>());
        Assert.Equal((Agv1, TrafficFactory.Start), (lost.Agv, lost.LastContactAt));
        Assert.True(service.GetAgv(Agv1).ContactMaybeLost);

        await AdvanceAsync(service, time, TimeSpan.FromMinutes(5));
        Assert.Single(events.Published.OfType<AgvContactLost>()); // 知らせるのは1回
    }

    [Fact]
    public async Task 決めた時間より前にGETが来れば数え直す()
    {
        var (service, events, time) = Create();
        using var _ = service;
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));

        await AdvanceAsync(service, time, TimeSpan.FromSeconds(40));
        await service.HandleCommandRequestAsync(Agv1, 1, None);
        await AdvanceAsync(service, time, TimeSpan.FromSeconds(40));
        Assert.Empty(events.Published.OfType<AgvContactLost>());

        await AdvanceAsync(service, time, TimeSpan.FromSeconds(20));
        Assert.Single(events.Published.OfType<AgvContactLost>());
    }

    [Fact]
    public async Task 通知が来ても来たとみなす()
    {
        var (service, events, time) = Create();
        using var _ = service;
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));

        await AdvanceAsync(service, time, TimeSpan.FromSeconds(40));
        await service.HandleBatteryChangedAsync(Agv1, 80, AgvChargingReport.NotReported, None);
        await AdvanceAsync(service, time, TimeSpan.FromSeconds(40));

        Assert.Empty(events.Published.OfType<AgvContactLost>());
    }

    [Fact]
    public async Task また来たら通信が切れているおそれを解いて知らせまた知らせられるようにする()
    {
        var (service, events, time) = Create();
        using var _ = service;
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await AdvanceAsync(service, time, TimeSpan.FromSeconds(60));

        await service.HandleCommandRequestAsync(Agv1, 1, None);

        Assert.False(service.GetAgv(Agv1).ContactMaybeLost);
        Assert.Equal(Agv1, Assert.Single(events.Published.OfType<AgvContactRestored>()).Agv);

        await AdvanceAsync(service, time, TimeSpan.FromSeconds(60));
        Assert.Equal(2, events.Published.OfType<AgvContactLost>().Count());
    }

    [Fact]
    public async Task 通信が切れているおそれでも予約と行き先はそのまま()
    {
        var (service, _, time) = Create();
        using var __ = service;
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.None, "transport-1", None);
        var reserved = service.GetAgv(Agv1).ReservedPanels;

        await AdvanceAsync(service, time, TimeSpan.FromSeconds(60));

        var view = service.GetAgv(Agv1);
        Assert.True(view.ContactMaybeLost);
        Assert.Equal(reserved, view.ReservedPanels);
        Assert.Equal(new PanelId("S"), service.DestinationOf(Agv1));
    }

    [Fact]
    public async Task 決めた時間は設定で変えられる()
    {
        var (service, events, time) = Create(TimeSpan.FromSeconds(10));
        using var _ = service;
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));

        await AdvanceAsync(service, time, TimeSpan.FromSeconds(10));

        Assert.Single(events.Published.OfType<AgvContactLost>());
    }

    [Fact]
    public async Task 一度もGETも通知も来ていないAGVは見張らない()
    {
        var (service, events, time) = Create();
        using var _ = service;
        service.RegisterAgv(Agv1, TrafficFactory.Motion);

        await AdvanceAsync(service, time, TimeSpan.FromMinutes(5));

        Assert.Empty(events.Published.OfType<AgvContactLost>());
        Assert.False(service.GetAgv(Agv1).ContactMaybeLost);
    }
}
