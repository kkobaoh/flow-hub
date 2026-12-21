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

    [Fact]
    public void 受け渡しの相手から参照を作って相手に読み戻せる()
    {
        TransferPartner[] partners =
        [
            TransferPartner.Device(new DeviceSerialNumber("AA0001")),
            TransferPartner.Station(new StationSerialNumber("ST0001")),
            TransferPartner.Loader(new LoaderSerialNumber("LD0001")),
        ];

        var references = partners.Select(p => TransferPartnerReference.Of(p)).ToArray();

        Assert.Equal(["device:AA0001", "station:ST0001", "loader:LD0001"], references);
        foreach (var (partner, reference) in partners.Zip(references, (p, r) => (p, r)))
        {
            Assert.True(TransferPartnerReference.TryParse(reference, out var parsed));
            Assert.Equal(partner, parsed);
        }
    }

    [Theory]
    [InlineData("device:")]
    [InlineData("somewhere")]
    [InlineData("")]
    public void 読めない参照は受け渡しの相手にならない(string reference)
    {
        Assert.False(TransferPartnerReference.TryParse(reference, out var parsed));
        Assert.Null(parsed);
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
