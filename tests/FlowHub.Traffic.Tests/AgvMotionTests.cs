using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// AGV の動きの速さ（交通整理の公開の形。ルーティングの型を外へ出さないための、自前の型）のテスト。
/// </summary>
public class AgvMotionTests
{
    [Theory]
    [InlineData(0, 250, 90)]
    [InlineData(500, 0, 90)]
    [InlineData(500, 250, 0)]
    [InlineData(-1, 250, 90)]
    public void 速さは正の値でなければならない(double forward, double backward, double rotation)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new AgvMotion(forward, backward, rotation));
    }

    [Fact]
    public void 前進と後退と回転の速さを持つ()
    {
        var motion = new AgvMotion(500, 250, 90);

        Assert.Equal(500, motion.ForwardSpeedMmPerSecond);
        Assert.Equal(250, motion.BackwardSpeedMmPerSecond);
        Assert.Equal(90, motion.RotationSpeedDegreesPerSecond);
    }

    [Fact]
    public void ルーティングに頼むときは同じ速さで写す()
    {
        var profile = new AgvMotion(500, 250, 90).ToMotionProfile();

        Assert.Equal(500, profile.ForwardSpeedMmPerSecond);
        Assert.Equal(250, profile.BackwardSpeedMmPerSecond);
        Assert.Equal(90, profile.RotationSpeedDegreesPerSecond);
    }
}
