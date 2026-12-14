using FlowHub.HostLink.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// 上位システムとの連携のモード（docs/domain.md「上位システムとの連携のモード（MCS とスタンドアロン）」）。
/// </summary>
public sealed class HostLinkModesTests
{
    [Fact]
    public void モードはワークと消耗品で別々に持つ()
    {
        var modes = new HostLinkModes(HostLinkMode.Stage1, HostLinkMode.NotLinked);

        Assert.Equal(HostLinkMode.Stage1, modes.Work);
        Assert.Equal(HostLinkMode.NotLinked, modes.Consumable);
    }

    [Fact]
    public void モードは連携しないと段階1と段階2の3つ()
    {
        Assert.Equal([HostLinkMode.NotLinked, HostLinkMode.Stage1, HostLinkMode.Stage2], Enum.GetValues<HostLinkMode>());
    }

    [Fact]
    public void 決めていない値のモードは作れない()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostLinkModes((HostLinkMode)3, HostLinkMode.NotLinked));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostLinkModes(HostLinkMode.NotLinked, (HostLinkMode)(-1)));
    }
}
