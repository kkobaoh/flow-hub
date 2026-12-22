using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>配車の窓口のテスト：AGV の登録を変える・消す。</summary>
public class DispatchingAgvRegistrationTests
{
    // ---- AGV の登録を変える・消す（AGV と AGV の種類の登録の画面） ----

    [Fact]
    public async Task 積んだまま止まっているAGVと搬送を割り当てたAGVは外さずほかは外せる()
    {
        var (service, traffic, _) = await Setup(A);
        var id = await LoadedTransport(service, traffic);
        Assert.Equal(AgvRemovalResult.HasTransport, service.UnregisterAgv(Agv)); // 搬送を割り当てている

        await service.CancelAsync(id, TransportCancelScope.AnyStage, None); // 積んだまま止まる
        Assert.Equal(AgvRemovalResult.Loaded, service.UnregisterAgv(Agv));
        Assert.True(service.IsLoaded(Agv));

        service.RegisterAgv(new AgvSerialNumber("AG0002"), CarrierX, 20, 80);
        Assert.Equal(AgvRemovalResult.Unregistered, service.UnregisterAgv(new AgvSerialNumber("AG0002")));
        Assert.Equal(AgvRemovalResult.NotFound, service.UnregisterAgv(new AgvSerialNumber("AG0002")));
    }

    [Fact]
    public async Task キャリアの種類を変えたら次の割り当てから新しいキャリアの種類で選ぶ()
    {
        var (service, _, _) = await Setup(A);
        service.UpdateCarrier(Agv, new CarrierTypeId("Y"));

        await service.RequestTransportAsync(Order(), None); // キャリアの種類 X の搬送

        Assert.Single(service.ListTransports(), t => t.Progress is WaitingForAgv); // Y の AGV には割り当てない
    }
}
