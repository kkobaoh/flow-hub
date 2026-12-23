using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Infrastructure;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>DB に残す文字を確かめる（変えると、前に残した記録を読めなくなる。書いて読むだけのテストでは、変わったことに気づけない）。</summary>
public class HostLinkColumnsTests
{
    [Fact]
    public void 装置とローダーは決まった文字で残しその文字から戻せる()
    {
        var device = WorkAcceptor.Device(new DeviceSerialNumber("GR-01"));
        var loader = WorkAcceptor.Loader(new LoaderSerialNumber("LD-01"));

        Assert.Equal(("device", "GR-01"), HostLinkColumns.PlaceText(device));
        Assert.Equal(("loader", "LD-01"), HostLinkColumns.PlaceText(loader));
        Assert.Equal(device, HostLinkColumns.Place("device", "GR-01"));
        Assert.Equal(loader, HostLinkColumns.Place("loader", "LD-01"));
    }
}
