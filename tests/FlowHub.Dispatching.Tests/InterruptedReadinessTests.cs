using FlowHub.Dispatching.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Tests;

/// <summary>中断した搬送を、いまやり直すか取りやめてよいかの決まりのテスト（配車と画面で同じ決まりを使う）。</summary>
public sealed class InterruptedReadinessTests
{
    [Theory]
    [InlineData(AgvState.Idle, ControlStatus.Auto, InterruptedReadiness.Ready)]
    [InlineData(AgvState.Error, ControlStatus.Auto, InterruptedReadiness.AgvNotIdle)]
    [InlineData(AgvState.EmergencyStopped, ControlStatus.Auto, InterruptedReadiness.AgvNotIdle)]
    [InlineData(AgvState.ResettingPosition, ControlStatus.Manual, InterruptedReadiness.AgvNotIdle)] // 先に、位置リセットを知らせる
    [InlineData(AgvState.Idle, ControlStatus.Manual, InterruptedReadiness.AgvNotAuto)]
    public void 待機中でオートのAGVの搬送だけを選べる(AgvState state, ControlStatus control, InterruptedReadiness expected)
    {
        var agv = new AgvView(new AgvSerialNumber("AG0001"), AgvPosition.Unknown, state, CarrierRaised: false, CumulativeDistanceMm: 0, control);

        Assert.Equal(expected, InterruptedReadinessRule.Of(agv));
    }
}
