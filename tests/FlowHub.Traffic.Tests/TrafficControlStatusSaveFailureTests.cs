using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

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

    [Fact]
    public async Task 切り離しから戻す位置リセットの完了で切り替えを残せなければ失敗にして位置リセット待ちのまま変えず送り直しの完了で切り替える()
    {
        var store = new FailingControlStatusStore();
        using var service = TrafficFactory.Create(TrafficFactory.Crossroads(), new IgnoringPublisher(), TrafficFactory.Clock(), controlStatuses: store);
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180), control: ControlStatus.Locked);
        Assert.True(await service.ChangeControlStatusAsync(Agv1, ControlStatus.Detached, PositionReset.None, None));
        Assert.True(await service.ChangeControlStatusAsync(Agv1, ControlStatus.Manual, new PositionResetTo(new PanelId("E"), new Heading(270)), None));
        var reset = (await service.HandleCommandRequestAsync(Agv1, -1, None)).OfType<PositionResetCommand>().Last(); // 切り離しから戻すために送った位置リセット
        store.FailSaves = true;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.HandlePositionResetCompletedAsync(Agv1, reset.Number, None));

        Assert.Equal((ControlStatus.Detached, AgvState.ResettingPosition), (service.GetAgv(Agv1).Control, service.GetAgv(Agv1).State)); // 位置リセットの完了も受けていないまま

        store.FailSaves = false; // 残せるようになった。AGV が同じ完了を送り直す
        Assert.Equal(NotificationOutcome.Accepted, await service.HandlePositionResetCompletedAsync(Agv1, reset.Number, None));
        Assert.Equal(ControlStatus.Manual, service.GetAgv(Agv1).Control);
        Assert.Equal(ControlStatus.Manual, store.StatusOf(Agv1));
    }
}
