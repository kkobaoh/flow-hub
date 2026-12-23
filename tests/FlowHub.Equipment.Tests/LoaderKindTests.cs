using FlowHub.Equipment.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>ローダーの種類（docs/domain/works.md「シリアルナンバー（装置、ステーション、ローダー、AGV）」）のテスト。</summary>
public class LoaderKindTests
{
    [Fact]
    public void 自由に入れる文字で前後の空白は落とす()
    {
        Assert.Equal("LD", new LoaderKind(" LD ").Value);
        Assert.Equal("搬入口", new LoaderKind("搬入口").ToString());
        Assert.NotEqual(new LoaderKind("LD"), new LoaderKind("ld"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void 空のローダーの種類は作れない(string value) => Assert.ThrowsAny<ArgumentException>(() => new LoaderKind(value));

    [Fact]
    public void 決まった形のシリアルナンバーなら先頭の2文字が既定の値になる()
    {
        Assert.True(LoaderKind.TryDefaultFor(new LoaderSerialNumber("LD0001"), out var kind));

        Assert.Equal(new LoaderKind("LD"), kind);
    }

    [Theory]
    [InlineData("1号機")]
    [InlineData("ld0001")] // 小文字
    [InlineData("LD001")] // 数字が3桁
    [InlineData("L")]
    public void シリアルナンバーの形が違えば既定の値はない(string value) =>
        Assert.False(LoaderKind.TryDefaultFor(new LoaderSerialNumber(value), out _));
}
