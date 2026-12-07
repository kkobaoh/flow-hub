using FlowHub.Equipment.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>ステーションのシリアルナンバー（ステーションを、これだけで見分ける）のテスト。</summary>
public class StationSerialNumberTests
{
    [Fact]
    public void 文字から作れシリアルナンバーの形を読める()
    {
        var station = new StationSerialNumber("ST0001");

        Assert.Equal("ST0001", station.Value);
        Assert.Equal("ST0001", station.ToString());
        Assert.Equal(new SerialNumber("ST0001"), station.Serial);
        Assert.Equal("ST", Assert.IsType<StandardSerialForm>(station.Serial.Form).Prefix);
    }

    [Fact]
    public void 形が違っても受け付け空は断る()
    {
        Assert.IsType<NonStandardSerialForm>(new StationSerialNumber("検査台").Serial.Form);
        Assert.ThrowsAny<ArgumentException>(() => new StationSerialNumber(" "));
    }

    [Fact]
    public void 同じ文字なら同じステーション()
    {
        Assert.Equal(new StationSerialNumber("ST0001"), new StationSerialNumber("ST0001"));
        Assert.NotEqual(new StationSerialNumber("ST0001"), new StationSerialNumber("ST0002"));
    }
}
