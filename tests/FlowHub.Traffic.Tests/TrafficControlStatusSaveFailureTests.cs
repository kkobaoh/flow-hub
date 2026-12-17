using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// コントロールステータスを残せなかったときのテスト（docs/domain/system.md「状態を変える処理の順番」）。
/// 残してからメモリーを変える。残せなければ、その切り替えを失敗にして、状態を変えない。
/// </summary>
public class TrafficControlStatusSaveFailureTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>覚えるが、<see cref="FailSaves"/> のあいだは残せない（例外）保存場所（メモリーの保存場所と同じく、オートから始める）。</summary>
    private sealed class FailingControlStatusStore : IControlStatusStore
    {
        private readonly Dictionary<AgvSerialNumber, ControlStatus> _saved = [];

        public bool FailSaves { get; set; }

        public ControlStatus StatusOf(AgvSerialNumber id) => _saved.GetValueOrDefault(id, ControlStatus.Auto);

        public void Save(AgvSerialNumber id, ControlStatus status)
        {
            if (FailSaves)
            {
                throw new InvalidOperationException("DB に残せません。");
            }

            _saved[id] = status;
        }
    }

    [Fact]
    public async Task マニュアルへの切り替えを残せなければ失敗にしてコントロールステータスを変えない()
    {
        var store = new FailingControlStatusStore();
        using var service = TrafficFactory.Create(TrafficFactory.Crossroads(), new IgnoringPublisher(), TrafficFactory.Clock(), controlStatuses: store);
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        store.FailSaves = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ChangeControlStatusAsync(Agv1, ControlStatus.Manual, PositionReset.None, None));

        Assert.Equal(ControlStatus.Auto, service.GetAgv(Agv1).Control);
    }

    [Fact]
    public async Task 切り離しへの切り替えを残せなければ失敗にして予約を外さない()
    {
        var store = new FailingControlStatusStore();
        using var service = TrafficFactory.Create(TrafficFactory.Crossroads(), new IgnoringPublisher(), TrafficFactory.Clock(), controlStatuses: store);
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180), control: ControlStatus.Locked);
        store.FailSaves = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ChangeControlStatusAsync(Agv1, ControlStatus.Detached, PositionReset.None, None));

        Assert.Equal(ControlStatus.Locked, service.GetAgv(Agv1).Control);
        Assert.True(service.IsReservedByOther(new PanelId("N"), Agv2)); // 今いるパネルの予約は残る
    }
}
