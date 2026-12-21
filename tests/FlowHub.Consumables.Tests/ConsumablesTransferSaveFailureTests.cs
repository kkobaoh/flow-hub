using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 受け渡しの完了を DB に残せなかったときのテスト（docs/domain/system.md「受け渡しの完了を DB に残せなかったとき」。2026-12-10 に決定）。
/// メモリーを完了の前に戻して例外を返し、同じ完了がもう一度届いたら、はじめから扱う。
/// </summary>
public class ConsumablesTransferSaveFailureTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly ConsumableId C1 = new("C-1");
    private static readonly ConsumableId C2 = new("C-2");
    private static readonly TransportId Transport1 = new(1);
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    /// <summary>メモリーに残す。</summary>
    private sealed class MemoryHistory : IConsumableHistoryStore
    {
        public List<ConsumableHistoryEntry> Entries { get; } = [];

        public void Append(IReadOnlyList<ConsumableHistoryEntry> entries) => Entries.AddRange(entries);

        public ConsumableHistoryPage Read(ConsumableId consumable, int skip, int take) => new([], false);

        public void DeleteOlderThan(DateTimeOffset cutoff)
        {
        }
    }

    private sealed record Fixture(ConsumablesService Service, NoDispatching Dispatching, RecordingPersistence Saved, MemoryHistory History, EventRecorder Events);

    /// <summary>ステーション S1 に C-1、C-2 があり、搬送 1 でステーションから積む許可を出してある。</summary>
    private static async Task<Fixture> PermittedAsync()
    {
        var dispatching = new NoDispatching();
        var saved = new RecordingPersistence();
        var history = new MemoryHistory();
        var events = new EventRecorder();
        var service = ConsumablesFixture.Create(dispatching: dispatching, publisher: events, time: new FakeTimeProvider(Now), persistence: saved, history: history);
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [2]));
        service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.GrinderWheel]));
        service.RegisterProcessType(Process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("X"), 2)));
        service.RegisterConsumable(C1, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
        service.RegisterConsumable(C2, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
        await service.OnTransferPermissionRequestedAsync(
            new TransferPermissionRequested(EventMetadata.CreateRoot("test", new FakeTimeProvider(Now)), Transport1, ConsumablesService.Requester, [C1.Value, C2.Value], Endpoints.Station(Station), TransferSide.Load),
            None);
        saved.SavedConsumables.Clear();
        history.Entries.Clear();
        events.Published.Clear();
        return new Fixture(service, dispatching, saved, history, events);
    }

    [Fact]
    public async Task 完了を残せなければメモリーを完了の前に戻して例外を返し配車にも知らせない()
    {
        var f = await PermittedAsync();
        f.Saved.FailOnConsumables.Add(C2);

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReportTransferCompletedAsync(Transport1, [C1, C2], None));

        Assert.Equal(new AtStation(Station), f.Service.GetConsumable(C1).Location);
        Assert.Equal(new AtStation(Station), f.Service.GetConsumable(C2).Location);
        Assert.Empty(f.Dispatching.TransferCompleted);
        Assert.Empty(f.History.Entries); // 戻したので、これまでの動きにも残さない
        Assert.Empty(f.Events.Published);
    }

    [Fact]
    public async Task 残せなかった完了がもう一度届いたらはじめから扱う()
    {
        var f = await PermittedAsync();
        f.Saved.FailOnConsumables.Add(C2);
        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReportTransferCompletedAsync(Transport1, [C1, C2], None));
        f.Saved.FailOnConsumables.Clear();
        f.Saved.SavedConsumables.Clear();

        var report = await f.Service.ReportTransferCompletedAsync(Transport1, [C1, C2], None);

        Assert.False(report.HasMismatch);
        Assert.Equal(new OnAgv(Transport1), f.Service.GetConsumable(C1).Location);
        Assert.Equal(new OnAgv(Transport1), f.Service.GetConsumable(C2).Location);
        Assert.Equal([Transport1], f.Dispatching.TransferCompleted);
        Assert.Equal(
            [(C1, (ConsumableLocation)new OnAgv(Transport1)), (C2, new OnAgv(Transport1))],
            f.Saved.SavedConsumables.Where(s => s.Location is OnAgv).Select(s => (s.Id, s.Location)).Distinct());
        Assert.Equal(2, f.History.Entries.Count(e => e.Change is Moved)); // 1回ぶんだけ残す
    }

    [Fact]
    public async Task 残せなかったときは一部だけ残ることがない()
    {
        var f = await PermittedAsync();
        f.Saved.FailOnConsumables.Add(C2);

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReportTransferCompletedAsync(Transport1, [C1, C2], None));

        // 1つの束（トランザクション）で残すので、C-1 だけが AGV の中として残ることはない（2026-12-21）
        Assert.DoesNotContain(f.Saved.SavedConsumables, s => s.Location is OnAgv);
    }

    // ---- 配車へ知らせられなかったとき（R8 の #33。2026-12-21 にユーザーが決定） ----

    [Fact]
    public async Task 配車へ知らせられなければ記録は残したまま知らせて例外を返し届け直しで知らせ直す()
    {
        var f = await PermittedAsync();
        f.Dispatching.FailTransferCompleted = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => f.Service.ReportTransferCompletedAsync(Transport1, [C1, C2], None));

        Assert.Equal(new OnAgv(Transport1), f.Service.GetConsumable(C1).Location); // 所在は残したまま
        var notRelayed = Assert.Single(f.Events.Published.OfType<TransferCompletionNotRelayed>());
        Assert.Equal(Transport1, notRelayed.Transport);
        Assert.Contains(f.Events.Published, e => e is StockChanged); // 所在は変わったので、計画には知らせる

        f.Dispatching.FailTransferCompleted = false;
        f.Saved.SavedConsumables.Clear();
        var again = await f.Service.ReportTransferCompletedAsync(Transport1, [C1, C2], None); // 受け渡しの窓口が、同じ完了を届け直した

        Assert.False(again.HasMismatch);
        Assert.Equal([Transport1], f.Dispatching.TransferCompleted); // 知らせ直した
        Assert.Empty(f.Saved.SavedConsumables); // 記録は変えない
        Assert.Equal(2, f.History.Entries.Count(e => e.Change is Moved)); // これまでの動きも1回ぶんだけ

        await f.Service.ReportTransferCompletedAsync(Transport1, [C1, C2], None); // もう知らせたので、何もしない
        Assert.Equal([Transport1], f.Dispatching.TransferCompleted);
    }
}
