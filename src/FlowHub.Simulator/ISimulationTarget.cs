using System.Diagnostics.CodeAnalysis;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Simulator;

/// <summary>
/// シミュレーターが通知を送る先（消耗品の管理）。テストで差し替えられるように、使う窓口だけを切り出す。
/// 受け渡しと装置、ステーションの在庫、プレートの3つの役割に分け、中の処理は、要る役割だけを受け取る。
/// </summary>
public interface ISimulationTarget : ITransferTarget, IStationStockTarget, IPlateTarget;

/// <summary>受け渡しの完了と、装置の中で起きたことを知らせる先。</summary>
public interface ITransferTarget
{
    /// <summary>受け渡しを終えた（積んだか降ろしたかと、出し入れした消耗品）。</summary>
    Task ReportTransferCompletedAsync(TransportId transport, TransferSide side, IReadOnlyList<ConsumableId> transferred, CancellationToken cancellationToken);

    /// <summary>入れ物の受け渡しを終えた（積んだか降ろしたかと、受け渡した入れ物の ID。消耗品のスタンダード）。</summary>
    Task ReportContainerTransferredAsync(TransportId transport, TransferSide side, ContainerId container, CancellationToken cancellationToken);

    /// <summary>装置が、届いた消耗品を、受け渡し部からストッカーのスロットに入れた。</summary>
    Task ReportStoredInStockerAsync(DeviceSerialNumber device, ConsumableId id, SlotRef slot, CancellationToken cancellationToken);

    /// <summary>装置の置き場所にあるプレートの種類（プレートがなければ false）。</summary>
    bool TryGetPlacedPlate(DeviceSerialNumber device, int place, [NotNullWhen(true)] out PlateTypeId? plateType);

    /// <summary>装置が、置き場所のプレートを使い終わり、プレートごとの回収を指示した。</summary>
    Task ReportPlateRecoveryRequestedAsync(DeviceSerialNumber device, int place, CancellationToken cancellationToken);
}

/// <summary>ステーションの在庫を読み、入庫・出庫・排出を知らせる先。</summary>
public interface IStationStockTarget
{
    IReadOnlyList<StationSerialNumber> Stations { get; }

    /// <summary>その品種の消耗品の種類を扱うステーション。</summary>
    IReadOnlyList<StationSerialNumber> StationsHandling(VarietyId variety);

    /// <summary>ステーションにある、届けられるその品種の新品（入庫した順）。</summary>
    IReadOnlyList<StationStock> GetStationStock(VarietyId variety);

    /// <summary>消耗品の品種（記録にないか、品種がわからなければ false）。</summary>
    bool TryGetVariety(ConsumableId id, [NotNullWhen(true)] out VarietyId? variety);

    void RegisterExpectedArrival(ConsumableId id, VarietyId variety);

    Task ReportReadAtStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken);

    Task ReportShippedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken);

    /// <summary>そのステーションにある、廃棄品にしてよい消耗品か（中古品で、人の確認を待っていない）。</summary>
    bool IsDiscardable(StationSerialNumber station, ConsumableId id);

    /// <summary>ステーションが、消耗品を廃棄品として排出した。</summary>
    Task ReportDiscardedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken);
}

/// <summary>頼まれたプレートと空のプレートを読み、作れるか、できたか、空のプレートの枚数を知らせる先。</summary>
public interface IPlateTarget
{
    /// <summary>頼まれたプレート（届け終えた、取りやめたなどで、なければ false）。</summary>
    bool TryGetPlateRequest(PlateRequestId request, [NotNullWhen(true)] out PlateRequestRecord? record);

    Task ReportPlateAnswerAsync(PlateRequestId request, PlateAnswer answer, CancellationToken cancellationToken);

    Task ReportPlateMadeAsync(PlateRequestId request, IReadOnlyList<ConsumableId> made, CancellationToken cancellationToken);

    /// <summary>ステーションの、そのプレートの種類の空のプレートの枚数。</summary>
    int EmptyPlates(StationSerialNumber station, PlateTypeId plateType);

    Task<EmptyPlatesReportResult> ReportEmptyPlatesAsync(StationSerialNumber station, PlateTypeId plateType, int count, EmptyPlatesReportNumber number, CancellationToken cancellationToken);
}
