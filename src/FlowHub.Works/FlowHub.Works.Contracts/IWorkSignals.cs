using FlowHub.Equipment.Contracts;

namespace FlowHub.Works.Contracts;

/// <summary>装置とローダーの知らせを受ける口（入庫した、受け入れできる、加工が終わった、取り出された）。上位と連携するときは、組み立てが、上位との連携の窓口へ渡すものに差し替える。</summary>
public interface IWorkSignals
{
    /// <summary>ローダーの「入庫した」を受ける。</summary>
    Task<WorkEntryResult> ReportEnteredAsync(LoaderSerialNumber loader, ReadWorkId read, CancellationToken cancellationToken);

    /// <summary>装置の「受け入れできる」を受ける（知らせ1回で1個）。</summary>
    Task<SignalResult> ReportDeviceAcceptingAsync(DeviceSerialNumber device, CancellationToken cancellationToken);

    /// <summary>ローダーの「出庫を受け入れできる」を受ける（知らせ1回で1個）。</summary>
    Task<SignalResult> ReportLoaderAcceptingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken);

    /// <summary>装置の「加工が終わった」を受ける（加工のリクエストで渡したワークの ID が添えられて届く）。ワークの形は、装置の出す形になる。</summary>
    Task<ProcessingFinishedResult> ReportProcessingFinishedAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken);

    /// <summary>ローダーの「取り出された」を受ける（取り出したワークの ID が添えられて届く）。ワークを記録から外す（システムの外へ出た）。</summary>
    Task<TakenOutResult> ReportTakenOutAsync(LoaderSerialNumber loader, WorkId work, CancellationToken cancellationToken);
}
