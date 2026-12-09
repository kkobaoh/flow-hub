using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>
/// 消耗品の管理が出した受け渡しの許可を覚える、受け渡しの窓口（Equipment）の代わり。中身ごと（ストッカー、ステーション、プレート）に分けて読める。
/// 完了は、テストが消耗品の管理に直接渡すので、ここでは受けない。
/// </summary>
internal sealed class RecordingTransferDesk : ITransferDesk
{
    public List<(string Requester, TransferPartner Partner, TransportId Transport, TransferSide Side, TransferContents Contents)> All { get; } = [];

    /// <summary>装置のストッカーとの受け渡しの許可。</summary>
    public IReadOnlyList<(DeviceSerialNumber Device, TransportId Transport, TransferSide Side, IReadOnlyList<CargoSlot> Cargo)> DeviceGrants =>
        [.. All.Where(g => g.Contents is StockerTransferContents).Select(g => (((DeviceTransferPartner)g.Partner).SerialNumber, g.Transport, g.Side, ((StockerTransferContents)g.Contents).Cargo))];

    /// <summary>ステーションとの受け渡しの許可。</summary>
    public IReadOnlyList<(StationSerialNumber Station, TransportId Transport, TransferSide Side, IReadOnlyList<ConsumableId> Cargo)> StationGrants =>
        [.. All.Where(g => g.Contents is StationTransferContents).Select(g => (((StationTransferPartner)g.Partner).SerialNumber, g.Transport, g.Side, ((StationTransferContents)g.Contents).Cargo))];

    /// <summary>装置とのプレートの受け渡しの許可。</summary>
    public IReadOnlyList<(DeviceSerialNumber Device, TransportId Transport, TransferSide Side, int Place, IReadOnlyList<ConsumableId> Cargo)> DevicePlateGrants =>
        [.. All.Where(g => g.Contents is DevicePlateTransferContents).Select(g => (((DeviceTransferPartner)g.Partner).SerialNumber, g.Transport, g.Side, ((DevicePlateTransferContents)g.Contents).Place, ((DevicePlateTransferContents)g.Contents).Cargo))];

    /// <summary>ステーションとの、頼んだプレートの受け渡しの許可。</summary>
    public IReadOnlyList<(StationSerialNumber Station, TransportId Transport, TransferSide Side, PlateRequestId Request)> StationPlateGrants =>
        [.. All.Where(g => g.Contents is StationPlateTransferContents).Select(g => (((StationTransferPartner)g.Partner).SerialNumber, g.Transport, g.Side, ((StationPlateTransferContents)g.Contents).Request))];

    public Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken)
    {
        All.Add((requester, partner, transport, side, contents));
        return Task.CompletedTask;
    }

    public Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken) =>
        throw new NotSupportedException("テストは、完了を消耗品の管理に直接渡します。");
}
