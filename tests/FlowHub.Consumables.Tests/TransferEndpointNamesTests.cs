using FlowHub.Consumables.Domain;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 受け渡しの相手の参照を、画面に出す名前にするテスト。
/// </summary>
public class TransferEndpointNamesTests
{
    [Fact]
    public void 装置とステーションの参照はその番号にする()
    {
        Assert.Equal("AA0001", TransferEndpointNames.DisplayName(Endpoints.Device(new DeviceSerialNumber("AA0001"))));
        Assert.Equal("ST0001", TransferEndpointNames.DisplayName(Endpoints.Station(new StationSerialNumber("ST0001"))));
    }

    [Fact]
    public void 読めない参照はそのまま出す()
    {
        Assert.Equal("somewhere", TransferEndpointNames.DisplayName("somewhere"));
    }
}
