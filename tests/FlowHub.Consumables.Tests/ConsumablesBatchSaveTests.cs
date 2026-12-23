using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// ロックの中で変えたものを、ロックを外すときに1つの束（トランザクション）で残し、残せなければロックに入る前の状態に戻して処理を失敗にするテスト
/// （docs/domain/system.md「状態を変える処理の順番」。R8 の残り #19、R13。2026-12-21）。
/// </summary>
public class ConsumablesBatchSaveTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly ProcessTypeId Process = new("P");
    private static readonly VarietyId VarietyA = new("A");
    private static readonly ConsumableId C1 = new("C-1");
    private static readonly ConsumableId C2 = new("C-2");

    private static (ConsumablesService Service, RecordingPersistence Saved) Setup()
    {
        var saved = new RecordingPersistence();
        var service = ConsumablesFixture.Create(persistence: saved);
        service.RegisterDevice(new DeviceLayout(Device, new PanelId("D"), SlotsPerStocker: [2]));
        service.RegisterStation(new StationLayout(Station, new PanelId("S"), [ConsumableKind.GrinderWheel]));
        service.RegisterProcessType(Process);
        service.RegisterKind(new ConsumableKindSettings(ConsumableKind.GrinderWheel, Process, new CarrierCarriage(new CarrierTypeId("X"), 2)));
        return (service, saved);
    }

    [Fact]
    public void ロックの中で変えたものは1つの束で残す()
    {
        var (service, saved) = Setup();
        var before = saved.Batches;

        service.RegisterConsumable(C1, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));

        Assert.Equal(before + 1, saved.Batches);
        Assert.Equal([C1], saved.SavedConsumables.Select(c => c.Id));
    }

    [Fact]
    public void 読むだけの処理の中で消耗品の記録を変えたら例外にする()
    {
        using var state = new ConsumablesState(TimeProvider.System, persistence: null, NoConsumableHistory.Instance, NoDiscardedConsumables.Instance, outbound: null!);
        state.Ledger.Put(new ConsumableItem(C1, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station)));
        state.Ledger.TakeChanged();

        Assert.True(state.Read(() => state.Ledger.TryFind(C1, out _)));
        Assert.Throws<InvalidOperationException>(() => state.Read(() => state.Ledger.Drop(C1)));
        state.Ledger.TakeChanged();
        Assert.False(state.Read(() => state.Ledger.TryFind(C1, out _))); // ロックは外れているので、また読める
    }

    [Fact]
    public void 後始末で残せなければロックの中の変更を戻して例外を返しそのあとも使える()
    {
        var (service, saved) = Setup();
        saved.FailOnConsumables.Add(C1);

        Assert.Throws<InvalidOperationException>(() =>
            service.RegisterConsumable(C1, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station)));

        Assert.False(service.TryGetConsumable(C1, out _)); // メモリーも、ロックに入る前に戻す
        Assert.Empty(saved.SavedConsumables);

        saved.FailOnConsumables.Clear();
        service.RegisterConsumable(C2, VarietyA, ConsumableKind.GrinderWheel, ConsumableCondition.New, new AtStation(Station));
        Assert.True(service.TryGetConsumable(C2, out _));
        Assert.False(service.TryGetConsumable(C1, out _));
        Assert.Equal([C2], saved.SavedConsumables.Select(c => c.Id)); // 戻した C-1 は、残し直さない
    }
}
