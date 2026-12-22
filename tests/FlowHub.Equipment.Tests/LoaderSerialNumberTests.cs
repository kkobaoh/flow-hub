using FlowHub.Equipment.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>ローダーのシリアルナンバー（ローダーを、これだけで見分ける）のテスト。</summary>
public class LoaderSerialNumberTests
{
    [Fact]
    public void 文字から作れる()
    {
        var station = new LoaderSerialNumber("LD0001");

        Assert.Equal("LD0001", station.Value);
        Assert.Equal("LD0001", station.ToString());
    }

    [Fact]
    public void 形が違っても受け付け空は断る()
    {
        Assert.Equal("入庫口", new LoaderSerialNumber("入庫口").Value);
        Assert.ThrowsAny<ArgumentException>(() => new LoaderSerialNumber(""));
        Assert.ThrowsAny<ArgumentException>(() => new LoaderSerialNumber(" "));
    }

    [Fact]
    public void 同じ文字なら同じローダーで大文字と小文字は別のものにする()
    {
        Assert.Equal(new LoaderSerialNumber("LD0001"), new LoaderSerialNumber("LD0001"));
        Assert.NotEqual(new LoaderSerialNumber("LD0001"), new LoaderSerialNumber("LD0002"));
        Assert.NotEqual(new LoaderSerialNumber("LD0001"), new LoaderSerialNumber("ld0001"));
    }
}
