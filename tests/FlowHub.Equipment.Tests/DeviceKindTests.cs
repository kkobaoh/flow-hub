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

    [Theory]
    [InlineData("1号機")]
    [InlineData("D-1")] // これまでの ID のような形（記号と番号）
    [InlineData("dr0001")] // 小文字
    [InlineData("DR001")] // 数字が3桁
    [InlineData("DR00001")] // 数字が5桁
    [InlineData("D10001")] // 先頭がアルファベット2文字でない
    [InlineData("ＤＲ0001")] // 全角のアルファベット
    [InlineData("DR０００１")] // 全角の数字
    [InlineData(" DR0001")] // 前に空白
    [InlineData("D")]
    public void シリアルナンバーの形が違えば既定の値はない(string value)
    {
        Assert.IsType<NoDefaultDeviceKind>(DeviceKind.DefaultFor(new DeviceSerialNumber(value)));
    }
}
