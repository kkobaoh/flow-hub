using System.Diagnostics.CodeAnalysis;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// ステーションが廃棄品を排出したことの扱いのテスト（docs/domain/consumables.md「ステーション」。2026-12-22 に決定）。
/// </summary>
public class ConsumablesDiscardTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly StationSerialNumber Other = new("S2");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly VarietyId VarietyB = new("B");
    private static readonly ConsumableId C1 = new("C-1");
    private static readonly OperatorName Alice = new("alice");
    private static readonly DateTimeOffset Start = new(2026, 12, 22, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    private sealed class MemoryDiscarded : IDiscardedConsumableStore
    {
        public Dictionary<ConsumableId, DiscardedConsumable> Records { get; } = [];

        public void SaveDiscarded(DiscardedConsumable discarded) => Records[discarded.Id] = discarded;

        public void DeleteDiscarded(ConsumableId id) => Records.Remove(id);

        public bool TryFindDiscarded(ConsumableId id, [NotNullWhen(true)] out DiscardedConsumable? discarded) => Records.TryGetValue(id, out discarded);

        public void DeleteDiscardedOlderThan(DateTimeOffset cutoff)
        {
            foreach (var old in Records.Values.Where(r => r.At < cutoff).ToArray())
            {
                Records.Remove(old.Id);
            }
        }
    }

    private sealed class MemoryHistory : IConsumableHistoryStore
    {
        public List<ConsumableHistoryEntry> Entries { get; } = [];

        public void Append(IReadOnlyList<ConsumableHistoryEntry> entries) => Entries.AddRange(entries);

        public ConsumableHistoryPage Read(ConsumableId consumable, int skip, int take) => new([], false);

        public void DeleteOlderThan(DateTimeOffset cutoff) => Entries.RemoveAll(e => e.At < cutoff);
    }

    private sealed record Fixture(ConsumablesService Service, MemoryDiscarded Discarded, MemoryHistory History, RecordingPublisher Events, FakeTimeProvider Clock);

    /// <summary>装置 D1、ステーション S1 と S2。S1 に、使い終えた C-1（品種 A）がある。</summary>
    private static Fixture Setup(ConsumableLocation? location = null)
    {
        var discarded = new MemoryDiscarded();
        var history = new MemoryHistory();
        var events = new RecordingPublisher();
        var clock = new FakeTimeProvider(Start);
        var service = ConsumablesFixture.Create(publisher: events, time: clock, persistence: new RecordingPersistence(), history: history, discarded: discarded);
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [3]));
        service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.GrinderWheel]));
        service.RegisterStation(new StationLayout(Other, new PanelId("S2"), [ConsumableKind.GrinderWheel]));
        var process = new ProcessTypeId("P");
        service.RegisterProcessType(process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, process, new CarrierCarriage(new CarrierTypeId("X"), 2)));
        service.RegisterVariety(VarietyA, ConsumableKind.GrinderWheel);
        service.RegisterVariety(VarietyB, ConsumableKind.GrinderWheel);
        service.RegisterConsumable(C1, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.Used, location ?? new AtStation(Station));
        return new Fixture(service, discarded, history, events, clock);
    }

    private static DiscardedConsumable Expected(DateTimeOffset at) =>
        new(C1, ConsumableVariety.Of(VarietyA), StoredKind.Of(ConsumableKind.GrinderWheel), ConsumableCondition.Used, Station, at);

    [Fact]
    public async Task 排出の知らせで在庫から外して廃棄した記録とこれまでの動きを残す()
    {
        var f = Setup();

        var report = await f.Service.ReportDiscardedFromStationAsync(Station, C1, None);

        Assert.Empty(report.Mismatched);
        Assert.False(f.Service.TryGetConsumable(C1, out _));
        Assert.Empty(f.Service.ReadConsumables());
        Assert.True(f.Service.TryFindDiscarded(C1, out var discarded));
        Assert.Equal(Expected(Start), discarded);
        Assert.Equal(new Moved(new InSystem(new AtStation(Station)), new DiscardedFrom(Station)), f.History.Entries[^1].Change);
        Assert.Empty(f.Events.Published.OfType<StationReportMismatched>());
    }

    [Fact]
    public async Task 同じ排出の知らせが重なっても何も変えず食い違いにもしない()
    {
        var f = Setup();
        await f.Service.ReportDiscardedFromStationAsync(Station, C1, None);
        var entries = f.History.Entries.Count;
        f.Clock.Advance(TimeSpan.FromMinutes(1));

        var report = await f.Service.ReportDiscardedFromStationAsync(Station, C1, None);

        Assert.Empty(report.Mismatched);
        Assert.Equal(Expected(Start), f.Discarded.Records[C1]); // 初めの日時のまま
        Assert.Equal(entries, f.History.Entries.Count);
    }

    [Fact]
    public async Task 記録上そのステーションにない消耗品の排出は知らせを正として廃棄にし食い違いを知らせる()
    {
        var f = Setup(new AtStation(Other));

        var report = await f.Service.ReportDiscardedFromStationAsync(Station, C1, None);

        Assert.Equal([C1], report.Mismatched);
        Assert.False(f.Service.TryGetConsumable(C1, out _));
        Assert.Equal(Station, f.Discarded.Records[C1].Station);
        var mismatched = Assert.Single(f.Events.Published.OfType<StationReportMismatched>());
        Assert.Equal((Station, StationReportKind.Discarded), (mismatched.Station, mismatched.Report));
    }

    [Fact]
    public async Task 未登録のIDの排出は記録を作らず食い違いとして知らせる()
    {
        var f = Setup();

        var report = await f.Service.ReportDiscardedFromStationAsync(Station, new ConsumableId("X-9"), None);

        Assert.Equal([new ConsumableId("X-9")], report.Mismatched);
        Assert.Empty(f.Discarded.Records);
    }

    [Fact]
    public async Task 廃棄したはずのIDを読み取ったら廃棄したときの中身のまま要確認で受け入れる()
    {
        var f = Setup();
        await f.Service.ReportDiscardedFromStationAsync(Station, C1, None);

        await f.Service.ReportReadAtStationAsync(Other, C1, None);

        Assert.Equal(new ConsumableView(C1, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.Used, new AtStation(Other), NeedsCheckReason.ReturnedAfterDiscard), f.Service.GetConsumable(C1));
        Assert.Empty(f.Service.GetStationStock(VarietyA));
        Assert.False(f.Service.TryFindDiscarded(C1, out _)); // 今の記録と、廃棄した記録の両方にはしない
    }

    [Fact]
    public async Task 廃棄したはずのIDは品種の対応があってもその品種の新品の要確認にして届けない()
    {
        var f = Setup();
        await f.Service.ReportDiscardedFromStationAsync(Station, C1, None);
        f.Service.RegisterExpectedArrival(C1, VarietyB);

        await f.Service.ReportReadAtStationAsync(Station, C1, None);

        Assert.Equal(new ConsumableView(C1, VarietyB, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station), NeedsCheckReason.ReturnedAfterDiscard), f.Service.GetConsumable(C1));
        Assert.Empty(f.Service.GetStationStock(VarietyB));
    }

    [Fact]
    public async Task 廃棄したあとで品種を消していたら読み取っても品種はわからないものとする()
    {
        var f = Setup();
        f.Discarded.Records[C1] = Expected(Start) with { Variety = ConsumableVariety.Of(new VarietyId("消した品種")) };
        await f.Service.ReportShippedFromStationAsync(Station, C1, None);

        await f.Service.ReportReadAtStationAsync(Station, C1, None);

        Assert.Equal(new ConsumableView(C1, null, null, ConsumableCondition.Used, new AtStation(Station), NeedsCheckReason.ReturnedAfterDiscard), f.Service.GetConsumable(C1));
    }

    [Fact]
    public async Task 廃棄したIDを手入力で登録したら廃棄した記録を消す()
    {
        var f = Setup();
        await f.Service.ReportDiscardedFromStationAsync(Station, C1, None);

        Assert.Equal(ManualEntryResult.Saved, await f.Service.RegisterManuallyAsync(C1, VarietyA, ConsumableCondition.New, new AtStation(Station), Alice, None));

        Assert.False(f.Service.TryFindDiscarded(C1, out _));
        Assert.Equal(NeedsCheckReason.NotNeeded, f.Service.GetConsumable(C1).Check);
    }

    [Fact]
    public async Task 残す期間を過ぎたらこれまでの動きと一緒に廃棄した記録も消す()
    {
        var f = Setup();
        await f.Service.ReportDiscardedFromStationAsync(Station, C1, None);

        f.Clock.Advance(TimeSpan.FromDays(365)); // ちょうどは残す
        f.Service.PurgeHistory(TimeSpan.FromDays(365));
        Assert.True(f.Service.TryFindDiscarded(C1, out _));

        f.Clock.Advance(TimeSpan.FromTicks(1));
        f.Service.PurgeHistory(TimeSpan.FromDays(365));
        Assert.False(f.Service.TryFindDiscarded(C1, out _));
        Assert.Empty(f.History.Entries);
    }
}
