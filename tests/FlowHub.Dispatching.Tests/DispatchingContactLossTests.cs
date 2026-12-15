using FlowHub.Traffic.Contracts;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 通信が切れているおそれのある AGV は、新しい搬送の割り当ての候補から外し、また来たら候補に戻すことのテスト
/// （docs/domain/traffic.md「AGV との通信」。2026-12-10 に決定。D2）。
/// </summary>
public class DispatchingContactLossTests
{
    private static void MarkContactLost(FakeTraffic traffic, bool lost) =>
        traffic.Agvs[Agv] = traffic.Agvs[Agv] with { ContactMaybeLost = lost };

    [Fact]
    public async Task 通信が切れているおそれのあるAGVには新しい搬送を割り当てない()
    {
        var (service, traffic, _) = await Setup(A);
        MarkContactLost(traffic, lost: true);

        await service.RequestTransportAsync(Order(), None);

        Assert.DoesNotContain(traffic.Moves, m => m.CorrelationId.StartsWith("transport:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task 通信が戻ったら待っている搬送を割り当てる()
    {
        var (service, traffic, _) = await Setup(A);
        MarkContactLost(traffic, lost: true);
        var id = await service.RequestTransportAsync(Order(), None);

        MarkContactLost(traffic, lost: false);
        await service.OnAgvContactRestoredAsync(new AgvContactRestored(Meta(), Agv), None);

        Assert.Contains(traffic.Moves, m => m.Agv == Agv && m.To == S && m.CorrelationId == $"transport:{id}");
    }
}
