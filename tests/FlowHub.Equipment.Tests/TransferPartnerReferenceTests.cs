using FlowHub.Equipment.Contracts;

namespace FlowHub.Equipment.Tests;

/// <summary>配車に渡す「受け渡しの相手」の参照の書き方のテスト。</summary>
public class TransferPartnerReferenceTests
{
    [Fact]
    public void 装置とステーションとローダーの参照を作って読み戻せる()
    {
        var device = TransferPartnerReference.Of(new DeviceSerialNumber("AA0001"));
        var station = TransferPartnerReference.Of(new StationSerialNumber("ST0001"));
        var loader = TransferPartnerReference.Of(new LoaderSerialNumber("LD0001"));

        Assert.Equal(("device:AA0001", "station:ST0001", "loader:LD0001"), (device, station, loader));
        Assert.True(TransferPartnerReference.TryParseDevice(device, out var d));
        Assert.Equal(new DeviceSerialNumber("AA0001"), d);
        Assert.True(TransferPartnerReference.TryParseStation(station, out var s));
        Assert.Equal(new StationSerialNumber("ST0001"), s);
        Assert.True(TransferPartnerReference.TryParseLoader(loader, out var l));
        Assert.Equal(new LoaderSerialNumber("LD0001"), l);
        Assert.False(TransferPartnerReference.TryParseDevice(loader, out _));
    }

    [Theory]
    [InlineData("device:AA0001", "AA0001")]
    [InlineData("station:ST0001", "ST0001")]
    [InlineData("loader:LD0001", "LD0001")]
    [InlineData("device:", "device:")]
    [InlineData("somewhere", "somewhere")]
    public void 画面に出す名前はシリアルナンバーで読めない参照はそのまま(string reference, string expected)
    {
        Assert.Equal(expected, TransferPartnerReference.DisplayName(reference));
    }
}
