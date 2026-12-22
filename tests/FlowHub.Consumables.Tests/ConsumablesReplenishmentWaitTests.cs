using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Equipment.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 補充を頼んでから決めた時間入庫されないときの知らせのテスト（docs/domain/consumables.md「届けるときの選び方」。2026-12-10 に決定）。
/// </summary>
public class ConsumablesReplenishmentWaitTests
{
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly VarietyId VarietyB = new("B");
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed record Fixture(ConsumablesService Service, RecordingPublisher Events, FakeTimeProvider Time);

    /// <summary>ステーション S1。品種 A と B はグラインダーホイール。</summary>
    private static Fixture Setup(TimeSpan? overdueAfter = null)
    {
        var time = new FakeTimeProvider(T0);
        var events = new RecordingPublisher();
        var service = overdueAfter is { } after
            ? new ConsumablesService(new NoDispatching(), new RecordingTransferDesk(), new RecordingStations(), new IgnoringReplenishment(), events, time) { ReplenishmentOverdueAfter = after }
            : ConsumablesFixture.Create(publisher: events, time: time);
        service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.GrinderWheel]));
        service.RegisterProcessType(Process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("X"), 2)));
        service.RegisterVariety(VarietyA, ConsumableKind.GrinderWheel);
        service.RegisterVariety(VarietyB, ConsumableKind.GrinderWheel);
        return new Fixture(service, events, time);
    }

    private static async Task ArriveAsync(Fixture f, string id, VarietyId variety)
    {
        f.Service.RegisterExpectedArrival(new ConsumableId(id), variety);
        await f.Service.ReportReadAtStationAsync(Station, new ConsumableId(id), None);
    }

    private static async Task AdvanceAsync(Fixture f, TimeSpan by)
    {
        f.Time.Advance(by);
        await f.Service.WhenTimersIdleAsync();
    }

    private static ReplenishmentOverdue[] Overdue(Fixture f) => [.. f.Events.Published.OfType<ReplenishmentOverdue>()];

    [Fact]
    public async Task 補充を頼んでから60分入庫されなければ品種ごとに1回だけ知らせる()
    {
        var f = Setup();
        await f.Service.RequestReplenishmentAsync(VarietyA, 2, None);
        await AdvanceAsync(f, TimeSpan.FromMinutes(30));
        await f.Service.RequestReplenishmentAsync(VarietyA, 3, None); // 待っているあいだに増えても、待ちはじめから数える
        await f.Service.RequestReplenishmentAsync(VarietyB, 1, None);

        await AdvanceAsync(f, TimeSpan.FromMinutes(29));
        Assert.Empty(Overdue(f));
        await AdvanceAsync(f, TimeSpan.FromMinutes(1));
        await AdvanceAsync(f, TimeSpan.FromMinutes(120));

        var overdue = Assert.Single(Overdue(f), o => o.Variety == VarietyA);
        Assert.Equal((3, T0), (overdue.Outstanding, overdue.WaitingSince));
        Assert.Equal(T0.AddMinutes(30), Assert.Single(Overdue(f), o => o.Variety == VarietyB).WaitingSince);
    }

    [Fact]
    public async Task 決めた時間のうちに全部入庫されたら知らせない()
    {
        var f = Setup();
        await f.Service.RequestReplenishmentAsync(VarietyA, 1, None);
        await AdvanceAsync(f, TimeSpan.FromMinutes(10));

        await ArriveAsync(f, "A-1", VarietyA);
        await AdvanceAsync(f, TimeSpan.FromMinutes(120));

        Assert.Empty(Overdue(f));
    }

    [Fact]
    public async Task 一部だけ入庫されても待ちはじめから数えて残りの数を知らせる()
    {
        var f = Setup();
        await f.Service.RequestReplenishmentAsync(VarietyA, 2, None);
        await AdvanceAsync(f, TimeSpan.FromMinutes(30));
        await ArriveAsync(f, "A-1", VarietyA);

        await AdvanceAsync(f, TimeSpan.FromMinutes(30));

        Assert.Equal(1, Assert.Single(Overdue(f)).Outstanding);
    }

    [Fact]
    public async Task 全部入庫されたあとにまた頼んだらそこから数え直す()
    {
        var f = Setup();
        await f.Service.RequestReplenishmentAsync(VarietyA, 1, None);
        await AdvanceAsync(f, TimeSpan.FromMinutes(10));
        await ArriveAsync(f, "A-1", VarietyA);
        await AdvanceAsync(f, TimeSpan.FromMinutes(10));
        await f.Service.RequestReplenishmentAsync(VarietyA, 1, None);

        await AdvanceAsync(f, TimeSpan.FromMinutes(59));
        Assert.Empty(Overdue(f));
        await AdvanceAsync(f, TimeSpan.FromMinutes(1));

        Assert.Equal(T0.AddMinutes(20), Assert.Single(Overdue(f)).WaitingSince);
    }

    [Fact]
    public async Task 品種を消したら知らせない()
    {
        var f = Setup();
        await f.Service.RequestReplenishmentAsync(VarietyA, 1, None);

        await f.Service.DeleteVarietyAsync(VarietyA, None);
        await AdvanceAsync(f, TimeSpan.FromMinutes(120));

        Assert.Empty(Overdue(f));
    }

    [Fact]
    public async Task 待ちの数を0に戻したら知らせず次はまた足りない数だけ頼み判断のやり直しを知らせる()
    {
        var upstream = new RecordingUpstream();
        var events = new RecordingPublisher();
        var time = new FakeTimeProvider(T0);
        var service = ConsumablesFixture.Create(upstream: upstream, publisher: events, time: time);
        service.RegisterProcessType(Process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("X"), 2)));
        service.RegisterVariety(VarietyA, ConsumableKind.GrinderWheel);
        await service.RequestReplenishmentAsync(VarietyA, 2, None);

        Assert.Equal(ReplenishmentResetResult.Reset, await service.ResetReplenishmentWaitAsync(VarietyA, None));
        Assert.Equal(ReplenishmentResetResult.NotWaiting, await service.ResetReplenishmentWaitAsync(VarietyA, None));
        time.Advance(TimeSpan.FromMinutes(120));
        await service.WhenTimersIdleAsync();
        await service.RequestReplenishmentAsync(VarietyA, 2, None);

        Assert.Empty(events.Published.OfType<ReplenishmentOverdue>());
        Assert.Single(events.Published.OfType<StockChanged>()); // 0 に戻したときだけ（判断をやり直して、また頼む）
        Assert.Equal([(VarietyA, 2), (VarietyA, 2)], upstream.Replenishments);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ResetReplenishmentWaitAsync(new VarietyId("UNKNOWN"), None));
    }

    [Fact]
    public async Task 再起動したらDBから戻したまだ入庫されていない数のある品種は頼んだ時刻から数える()
    {
        var time = new FakeTimeProvider(T0);
        var events = new RecordingPublisher();
        var service = ConsumablesFixture.Create(publisher: events, time: time);
        var requestedAt = T0.AddMinutes(-50); // 再起動の 50分前に頼んだ（DB に残した待ちはじめの時刻）
        service.LoadConfiguration(new ConsumablesConfiguration([], [], [Process], [new VarietyConfiguration(VarietyA, ConsumableKind.GrinderWheel), new VarietyConfiguration(VarietyB, ConsumableKind.GrinderWheel)], [], [])
        {
            Kinds = [new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("X"), 2))],
            OutstandingReplenishments = [new OutstandingReplenishment(VarietyA, 2, requestedAt), new OutstandingReplenishment(VarietyB, 1, T0.AddMinutes(-90))],
        });

        // B は、もう期限を過ぎているので、起動してすぐ知らせる
        await service.WhenTimersIdleAsync();
        Assert.Equal(VarietyB, Assert.Single(events.Published.OfType<ReplenishmentOverdue>()).Variety);

        time.Advance(TimeSpan.FromMinutes(9));
        await service.WhenTimersIdleAsync();
        Assert.DoesNotContain(events.Published.OfType<ReplenishmentOverdue>(), o => o.Variety == VarietyA);
        time.Advance(TimeSpan.FromMinutes(1)); // 頼んでからちょうど 60分（ちょうどで過ぎた扱い）
        await service.WhenTimersIdleAsync();

        var overdue = Assert.Single(events.Published.OfType<ReplenishmentOverdue>(), o => o.Variety == VarietyA);
        Assert.Equal((2, requestedAt), (overdue.Outstanding, overdue.WaitingSince));
    }

    [Fact]
    public async Task 知らせるまでの時間を変えられる()
    {
        var f = Setup(overdueAfter: TimeSpan.FromMinutes(5));
        await f.Service.RequestReplenishmentAsync(VarietyA, 1, None);

        await AdvanceAsync(f, TimeSpan.FromMinutes(5));

        Assert.Single(Overdue(f));
        Assert.Equal(TimeSpan.FromMinutes(5), f.Service.ReplenishmentOverdueAfter);
    }
}
