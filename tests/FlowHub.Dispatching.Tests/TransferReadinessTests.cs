using FlowHub.Dispatching.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Tests;

/// <summary>受け渡しの許可を、いま出してよいかの決まりのテスト（plan.md PR-19）。</summary>
public class TransferReadinessTests
{
    private static readonly AgvSerialNumber Agv = new("AG0001");

    private static AssignedTo At(AssignedTransportStage stage, bool paused = false) => new(Agv, stage, paused);

    [Fact]
    public void 運転状態がスタートで受け渡し待ちなら出してよい()
    {
        Assert.Equal(TransferReadiness.Ready, TransferReadinessRule.Of(true, At(AssignedTransportStage.TransferringAtSource)));
        Assert.Equal(TransferReadiness.Ready, TransferReadinessRule.Of(true, At(AssignedTransportStage.TransferringAtDestination)));
    }

    [Fact]
    public void 停止中と一時停止と中断は出さない()
    {
        Assert.Equal(TransferReadiness.SystemStopped, TransferReadinessRule.Of(false, At(AssignedTransportStage.TransferringAtDestination, paused: true)));
        Assert.Equal(TransferReadiness.Paused, TransferReadinessRule.Of(true, At(AssignedTransportStage.TransferringAtDestination, paused: true)));
        Assert.Equal(TransferReadiness.Interrupted, TransferReadinessRule.Of(true, At(AssignedTransportStage.InterruptedDuringTransfer)));
        Assert.Equal(TransferReadiness.Interrupted, TransferReadinessRule.Of(false, At(AssignedTransportStage.Interrupted)));
    }

    [Fact]
    public void 受け渡しの段階でなければ受け渡しの段階ではない()
    {
        Assert.Equal(TransferReadiness.NotTransferring, TransferReadinessRule.Of(true, new WaitingForAgv()));
        Assert.Equal(TransferReadiness.NotTransferring, TransferReadinessRule.Of(true, At(AssignedTransportStage.MovingToDestination)));
    }
}
