using FlowHub.HostLink.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// 上位システムとの連携のモード（docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」）。
/// </summary>
public sealed class HostLinkModesTests
{
    [Fact]
    public void モードはワークと消耗品で別々に持つ()
    {
        var modes = new HostLinkModes(HostLinkMode.Standard, HostLinkMode.Integrated);

        Assert.Equal(HostLinkMode.Standard, modes.Work);
        Assert.Equal(HostLinkMode.Integrated, modes.Consumable);
    }

    [Fact]
    public void モードはインテグレーテッドとスタンダードとコネクテッドの3つ()
    {
        Assert.Equal([HostLinkMode.Integrated, HostLinkMode.Standard, HostLinkMode.Connected], Enum.GetValues<HostLinkMode>());
    }

    [Fact]
    public void 決めていない値のモードは作れない()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostLinkModes((HostLinkMode)3, HostLinkMode.Integrated));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostLinkModes(HostLinkMode.Integrated, (HostLinkMode)(-1)));
    }
}
