using FlowHub.Api.Composition;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>
/// 空のプレートの不足は、画面で知らせるだけで上位へは送らない（domain/host-link.md「上位システムとの連携」。2026-12-17 に決定）。
/// 画面の知らせと同じイベントを、外の相手の組へ伝える（仮の相手の組では、知らせを見た人が空のプレートを足すまねをする）。
/// </summary>
public class EmptyPlatesShortToPartnersTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>空のプレートの不足の知らせだけを覚える、外の相手の組。</summary>
    private sealed class RecordingPartners : IExternalPartners
    {
        public List<(StationSerialNumber Station, PlateTypeId PlateType)> Noticed { get; } = [];

        public ITransferGateway Transfers => throw new NotSupportedException();

        public IStationGateway Stations => throw new NotSupportedException();

        public IUpstreamGateway Upstream => throw new NotSupportedException();

        public IWorkProcessingGateway WorkProcessing => throw new NotSupportedException();

        public void Attach(ExternalPartnerTargets targets) => throw new NotSupportedException();

        public Task StartAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task WhenIdleAsync() => throw new NotSupportedException();

        public Task NoticeEmptyPlatesShortAsync(StationSerialNumber station, PlateTypeId plateType)
        {
            Noticed.Add((station, plateType));
            return Task.CompletedTask;
        }

        public void Dispose()
        {
            // 持っているものがない
        }
    }

    [Fact]
    public async Task 画面で知らせた空のプレートの不足をステーションごとに外の相手の組へ伝える()
    {
        using var partners = new RecordingPartners();
        var plate = new PlateTypeId("PL");
        var shortage = new PlateShortageNoticed(
            EventMetadata.CreateRoot("plate:DD0001:2", TimeProvider.System),
            new DeviceSerialNumber("DD0001"),
            2,
            plate,
            new PlateLack([new PlaceCount(new VarietyId("DA"), 2)], [new StationSerialNumber("ST0001"), new StationSerialNumber("ST0002")]));

        await new EmptyPlatesShortToPartners(partners).HandleAsync(shortage, Token);

        Assert.Equal([(new StationSerialNumber("ST0001"), plate), (new StationSerialNumber("ST0002"), plate)], partners.Noticed);
    }
}
