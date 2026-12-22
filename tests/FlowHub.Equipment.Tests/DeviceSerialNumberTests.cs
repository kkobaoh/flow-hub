using FlowHub.Equipment.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>装置のシリアルナンバー（装置を、これだけで見分ける）のテスト。</summary>
public class DeviceSerialNumberTests
{
    [Fact]
    public void 文字から作れる()
    {
        var device = new DeviceSerialNumber("AA0001");

        Assert.Equal("AA0001", device.Value);
        Assert.Equal("AA0001", device.ToString());
    }

    [Fact]
    public void 形が違っても受け付け空は断る()
    {
        Assert.Equal("1号機", new DeviceSerialNumber("1号機").Value);
        Assert.ThrowsAny<ArgumentException>(() => new DeviceSerialNumber(""));
        Assert.ThrowsAny<ArgumentException>(() => new DeviceSerialNumber(" "));
    }

    [Fact]
    public void 同じ文字なら同じ装置で大文字と小文字は別のものにする()
    {
        Assert.Equal(new DeviceSerialNumber("AA0001"), new DeviceSerialNumber("AA0001"));
        Assert.NotEqual(new DeviceSerialNumber("AA0001"), new DeviceSerialNumber("BB0001"));
        Assert.NotEqual(new DeviceSerialNumber("AA0001"), new DeviceSerialNumber("aa0001"));
    }
}
