using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Domain;

namespace FlowHub.Dispatching.Tests;

/// <summary>搬送の段階ごとの性質の表（段階を足すときに直すのは、ここだけにする。R7）のテスト。</summary>
public class TransportStagesTests
{
    [Fact]
    public void すべての段階が表にある()
    {
        Assert.Equal(Enum.GetValues<TransportStage>().Order(), TransportStages.All.Order());
    }

    [Fact]
    public void 割り当て済みの段階は同じ名前の段階として画面に出し割り当て前と終わった段階は出さない()
    {
        foreach (var stage in TransportStages.All)
        {
            var shown = TransportStages.Of(stage).Shown;
            if (stage is TransportStage.Waiting or TransportStage.Completed or TransportStage.Canceled)
            {
                Assert.Null(shown);
            }
            else
            {
                Assert.Equal(stage.ToString(), shown.ToString());
            }
        }
    }

    [Fact]
    public void 移動の段階とキャリアの上げ下げの段階()
    {
        Assert.Equal(
            [TransportStage.MovingToSource, TransportStage.MovingToDestination],
            TransportStages.All.Where(s => TransportStages.Of(s).IsMoving).Order());
        Assert.Equal(
            [TransportStage.LoweringAtSource, TransportStage.RaisingAtSource, TransportStage.LoweringAtDestination, TransportStage.RaisingAtDestination, TransportStage.RaisingForRetry],
            TransportStages.All.Where(s => TransportStages.Of(s).IsCarrier).Order());
        Assert.Equal(
            [TransportStage.TransferringAtSource, TransportStage.TransferringAtDestination],
            TransportStages.All.Where(s => TransportStages.Of(s).IsTransferring).Order());
    }
}
