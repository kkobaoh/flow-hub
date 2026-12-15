using FlowHub.Equipment.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>装置の種類（どんな加工ができるか。docs/domain/works.md「シリアルナンバー（装置、ステーション、ローダー、AGV）」）のテスト。</summary>
public class DeviceKindTests
{
    [Fact]
    public void 自由に入れる文字で前後の空白は落とす()
    {
        Assert.Equal("DR", new DeviceKind(" DR ").Value);
        Assert.Equal("ダイサー", new DeviceKind("ダイサー").ToString());
        Assert.Equal(new DeviceKind("DR"), new DeviceKind("DR "));
        Assert.NotEqual(new DeviceKind("DR"), new DeviceKind("dr"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void 空の装置の種類は作れない(string value)
    {
        Assert.ThrowsAny<ArgumentException>(() => new DeviceKind(value));
    }

    [Fact]
    public void 決まった形のシリアルナンバーなら先頭の2文字が既定の値になる()
    {
        var kind = Assert.IsType<DefaultDeviceKind>(DeviceKind.DefaultFor(new DeviceSerialNumber("DR0001")));

        Assert.Equal(new DeviceKind("DR"), kind.Kind);
    }

    [Fact]
    public void 形が違うシリアルナンバーには既定の値がない()
    {
        Assert.IsType<NoDefaultDeviceKind>(DeviceKind.DefaultFor(new DeviceSerialNumber("1号機")));
    }
}
