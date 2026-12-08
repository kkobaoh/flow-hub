using FlowHub.Equipment.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>ローダーのシリアルナンバー（ローダーを、これだけで見分ける）のテスト。</summary>
public class LoaderSerialNumberTests
{
    [Fact]
    public void 文字から作れシリアルナンバーの形を読める()
    {
        var station = new LoaderSerialNumber("LD0001");

        Assert.Equal("LD0001", station.Value);
        Assert.Equal("LD0001", station.ToString());
        Assert.Equal(new SerialNumber("LD0001"), station.Serial);
        Assert.Equal("LD", Assert.IsType<StandardSerialForm>(station.Serial.Form).Prefix);
    }

    [Fact]
    public void 形が違っても受け付け空は断る()
    {
        Assert.IsType<NonStandardSerialForm>(new LoaderSerialNumber("入庫口").Serial.Form);
        Assert.ThrowsAny<ArgumentException>(() => new LoaderSerialNumber(" "));
    }

    [Fact]
    public void 同じ文字なら同じローダー()
    {
        Assert.Equal(new LoaderSerialNumber("LD0001"), new LoaderSerialNumber("LD0001"));
        Assert.NotEqual(new LoaderSerialNumber("LD0001"), new LoaderSerialNumber("LD0002"));
    }
}
