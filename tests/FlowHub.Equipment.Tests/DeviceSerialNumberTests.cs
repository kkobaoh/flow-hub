using FlowHub.Equipment.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>装置のシリアルナンバー（装置を、これだけで見分ける）のテスト。</summary>
public class DeviceSerialNumberTests
{
    [Fact]
    public void 文字から作れシリアルナンバーの形を読める()
    {
        var device = new DeviceSerialNumber("AA0001");

        Assert.Equal("AA0001", device.Value);
        Assert.Equal("AA0001", device.ToString());
        Assert.Equal(new SerialNumber("AA0001"), device.Serial);
        Assert.Equal("AA", Assert.IsType<StandardSerialForm>(device.Serial.Form).Prefix);
    }

    [Fact]
    public void 形が違っても受け付け空は断る()
    {
        Assert.IsType<NonStandardSerialForm>(new DeviceSerialNumber("1号機").Serial.Form);
        Assert.ThrowsAny<ArgumentException>(() => new DeviceSerialNumber(" "));
    }

    [Fact]
    public void 同じ文字なら同じ装置()
    {
        Assert.Equal(new DeviceSerialNumber("AA0001"), new DeviceSerialNumber("AA0001"));
        Assert.NotEqual(new DeviceSerialNumber("AA0001"), new DeviceSerialNumber("BB0001"));
    }
}
