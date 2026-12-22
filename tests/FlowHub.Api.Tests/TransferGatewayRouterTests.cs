using FlowHub.Api.Composition;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>受け渡しの許可を、中身で相手の仮の実装へ振り分けるところのテスト。</summary>
public class TransferGatewayRouterTests
{
    private static readonly DeviceSerialNumber Device = new("AA0001");
    private static readonly StationSerialNumber Station = new("ST0001");
    private static readonly LoaderSerialNumber Loader = new("LD0001");
    private static readonly TransportId Transport = new(7);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>受けた許可を覚えておく。</summary>
    private sealed class RecordingGateway : ITransferGateway
    {
        public List<(TransferPartner Partner, TransportId Transport, TransferSide Side, TransferContents Contents)> Granted { get; } = [];

        public Task GrantTransferAsync(TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken)
        {
            Granted.Add((partner, transport, side, contents));
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task ワークの受け渡しはワークの相手へ渡し消耗品の相手へは渡さない()
    {
        var consumables = new RecordingGateway();
        var works = new RecordingGateway();
        var router = new TransferGatewayRouter(consumables, works);
        var contents = new WorkTransferContents(new WorkId("W-1"));

        await router.GrantTransferAsync(TransferPartner.Device(Device), Transport, TransferSide.Load, contents, Token);
        await router.GrantTransferAsync(TransferPartner.Loader(Loader), Transport, TransferSide.Unload, contents, Token);

        Assert.Equal(
            [(TransferPartner.Device(Device), Transport, TransferSide.Load, contents), (TransferPartner.Loader(Loader), Transport, TransferSide.Unload, contents)],
            works.Granted);
        Assert.Empty(consumables.Granted);
    }

    public static TheoryData<TransferContents> ConsumableContents =>
    [
        new StockerTransferContents([new CargoSlot(new ConsumableId("C-1"), new SlotRef(1, 1))]),
        new StationTransferContents([new ConsumableId("C-1")]),
        new DevicePlateTransferContents(1, [new ConsumableId("C-1")]),
        new StationPlateTransferContents(new PlateRequestId(3)),
    ];

    [Theory]
    [MemberData(nameof(ConsumableContents))]
    public async Task ワークでない受け渡しは消耗品の相手へ渡しワークの相手へは渡さない(TransferContents contents)
    {
        var consumables = new RecordingGateway();
        var works = new RecordingGateway();
        var router = new TransferGatewayRouter(consumables, works);

        await router.GrantTransferAsync(TransferPartner.Station(Station), Transport, TransferSide.Load, contents, Token);

        var granted = Assert.Single(consumables.Granted);
        Assert.Equal((TransferPartner.Station(Station), Transport, TransferSide.Load), (granted.Partner, granted.Transport, granted.Side));
        Assert.Same(contents, granted.Contents);
        Assert.Empty(works.Granted);
    }
}
