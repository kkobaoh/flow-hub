using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>配車の窓口のテスト：コントロールステータス。</summary>
public class DispatchingControlStatusTests
{
    // ---- コントロールステータス ----

    [Theory]
    [InlineData(ControlStatus.AssignmentPaused)]
    [InlineData(ControlStatus.Manual)]
    [InlineData(ControlStatus.Locked)]
    public async Task オートでないAGVには搬送を割り当てない(ControlStatus status)
    {
        var (service, traffic, _) = await Setup(A);
        await service.ChangeControlStatusAsync(Agv, status, PositionReset.None, None);

        await service.RequestTransportAsync(Order(), None);

        Assert.Empty(traffic.Moves);
    }

    [Fact]
    public async Task オートに戻したら待っている搬送を割り当てる()
    {
        var (service, traffic, _) = await Setup(A);
        await service.ChangeControlStatusAsync(Agv, ControlStatus.AssignmentPaused, PositionReset.None, None);
        await service.RequestTransportAsync(Order(), None);

        await service.ChangeControlStatusAsync(Agv, ControlStatus.Auto, PositionReset.None, None);

        Assert.Equal(S, Assert.Single(traffic.Moves).To);
    }

    [Theory]
    [InlineData(ControlStatus.Manual)]
    [InlineData(ControlStatus.Locked)]
    [InlineData(ControlStatus.Detached)]
    public async Task 搬送を割り当てているAGVはマニュアルとロックと切り離しに切り替えない(ControlStatus status)
    {
        var (service, traffic, _) = await Setup(A);
        await service.RequestTransportAsync(Order(), None);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.ChangeControlStatusAsync(Agv, status, PositionReset.None, None));
        Assert.Empty(traffic.ControlChanges);
    }

    [Fact]
    public async Task 搬送を割り当てているAGVでも割り当て停止には切り替えられる()
    {
        var (service, traffic, _) = await Setup(A);
        await service.RequestTransportAsync(Order(), None);

        await service.ChangeControlStatusAsync(Agv, ControlStatus.AssignmentPaused, PositionReset.None, None);

        Assert.Equal([(Agv, ControlStatus.AssignmentPaused)], traffic.ControlChanges);
    }

    [Fact]
    public async Task 割り当て停止のAGVも充電ポートへ向かわせる()
    {
        var (service, traffic, _) = await Setup(A);
        await service.ChangeControlStatusAsync(Agv, ControlStatus.AssignmentPaused, PositionReset.None, None);

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);

        Assert.Equal(CP, Assert.Single(traffic.Moves).To);
    }

    [Fact]
    public async Task 充電ポートへ向かう途中でマニュアルにしたらオートに戻したときにもう一度探して向かわせる()
    {
        var (service, traffic, _) = await Setup(A);
        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);

        await service.ChangeControlStatusAsync(Agv, ControlStatus.Manual, PositionReset.None, None); // 交通整理が行き先を捨てる
        await service.ChangeControlStatusAsync(Agv, ControlStatus.Auto, PositionReset.None, None);

        Assert.Equal(2, traffic.Moves.Count(m => m.To == CP));
    }

    [Fact]
    public async Task マニュアルの間は充電ポートへ向かわせずオートに戻したら向かわせる()
    {
        var (service, traffic, _) = await Setup(A);
        await service.ChangeControlStatusAsync(Agv, ControlStatus.Manual, PositionReset.None, None);

        await service.OnAgvBatteryChangedAsync(new AgvBatteryChanged(Meta(), Agv, 19), None);
        Assert.Empty(traffic.Moves);

        await service.ChangeControlStatusAsync(Agv, ControlStatus.Auto, PositionReset.None, None);
        Assert.Equal(CP, Assert.Single(traffic.Moves).To);
    }
}
