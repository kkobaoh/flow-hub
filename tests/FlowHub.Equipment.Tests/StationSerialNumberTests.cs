using FlowHub.Equipment.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>ステーションのシリアルナンバー（ステーションを、これだけで見分ける）のテスト。</summary>
public class StationSerialNumberTests
{
    [Fact]
    public void 文字から作れる()
    {
        var station = new StationSerialNumber("ST0001");

        Assert.Equal("ST0001", station.Value);
        Assert.Equal("ST0001", station.ToString());
    }

    [Fact]
    public void 形が違っても受け付け空は断る()
    {
        Assert.Equal("検査台", new StationSerialNumber("検査台").Value);
        Assert.ThrowsAny<ArgumentException>(() => new StationSerialNumber(""));
        Assert.ThrowsAny<ArgumentException>(() => new StationSerialNumber(" "));
    }

    [Fact]
    public void 同じ文字なら同じステーションで大文字と小文字は別のものにする()
    {
        Assert.Equal(new StationSerialNumber("ST0001"), new StationSerialNumber("ST0001"));
        Assert.NotEqual(new StationSerialNumber("ST0001"), new StationSerialNumber("ST0002"));
        Assert.NotEqual(new StationSerialNumber("ST0001"), new StationSerialNumber("st0001"));
    }
}
