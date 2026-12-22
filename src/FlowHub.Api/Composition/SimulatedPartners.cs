using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Simulator;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 仮の相手の組（本物の通信ができるまでの代わり）。消耗品の装置・ステーション・上位システムは FlowHub.Simulator の <see cref="ConsumablePartnersSimulator"/>、
/// ワークを扱う装置とローダーは <see cref="WorkEquipmentSimulator"/>。受け渡しの許可は、中身で2つへ振り分ける（<see cref="TransferGatewayRouter"/>）。
/// </summary>
internal sealed class SimulatedPartners : IExternalPartners
{
    private readonly ConsumablePartnersSimulator _consumables;
    private readonly WorkEquipmentSimulator _works;

    private SimulatedPartners(ConsumablePartnersSimulator consumables, WorkEquipmentSimulator works)
    {
        _consumables = consumables;
        _works = works;
        Transfers = new TransferGatewayRouter(consumables, works);
    }

    /// <summary>仮の相手の組を作る（待ち時間は設定の <see cref="SimulatorOptions"/>）。</summary>
    /// <param name="workMode">
    /// ワークの搬送のモード。上位と連携しているとき（スタンダード・コネクテッド）は、仮のローダーは、間隔ごとの「入庫した」を出さない。
    /// コネクテッドでは、仮の装置は、ワークを降ろし終えたら、上位が加工を頼んだものとして、加工の時間のあとに「加工が終わった」を知らせる。
    /// </param>
    public static SimulatedPartners Create(SimulatorOptions options, TimeProvider timeProvider, ILoggerFactory loggerFactory, HostLinkMode workMode)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(loggerFactory);

        return new SimulatedPartners(
            new ConsumablePartnersSimulator(options, timeProvider, loggerFactory.CreateLogger<ConsumablePartnersSimulator>()),
            new WorkEquipmentSimulator(options, timeProvider, loggerFactory.CreateLogger<WorkEquipmentSimulator>()) { WorkMode = workMode });
    }

    public ITransferGateway Transfers { get; }

    public IStationGateway Stations => _consumables;

    public IUpstreamGateway Upstream => _consumables;

    public IWorkProcessingGateway WorkProcessing => _works;

    /// <summary>画面の空のプレートの不足の知らせを見た人が、補充の待ち時間のあとに空のプレートを1枚足す（仮のステーション）。</summary>
    public Task NoticeEmptyPlatesShortAsync(StationSerialNumber station, PlateTypeId plateType) => _consumables.NoticeEmptyPlatesShortAsync(station, plateType);

    public void Attach(ExternalPartnerTargets targets)
    {
        ArgumentNullException.ThrowIfNull(targets);

        // シミュレーターの通知も、処理を終えたあとに後始末をする
        _consumables.Attach(new ConsumablesSimulationTarget(targets.Consumables, targets.Transfers, targets.AfterWork), targets.AfterWork);
        _works.Attach(targets.Transfers, targets.Works, targets.WorkSignals, targets.WorkSettings, targets.AfterWork);
    }

    /// <summary>ワークを扱う装置とローダーの仮の相手が、起動したときの知らせ（受け入れできる）を出し、間隔ごとの入庫を始める。</summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _works.AnnounceReadyAsync(cancellationToken).ConfigureAwait(false);
        _works.StartEntries();
    }

    public async Task WhenIdleAsync()
    {
        // 待ち時間はどれも 0 より長いので、待ち終えた知らせが足した次の知らせは、まだ時刻が来ていない（2つを順に待てば足りる）
        await _consumables.WhenIdleAsync().ConfigureAwait(false);
        await _works.WhenIdleAsync().ConfigureAwait(false);
    }

    /// <summary>ワークの装置とローダーの仮の相手の、加工の時間と取り出すまでの時間を、頼まれるたびに決める関数にする（構成を比べるシミュレーション）。</summary>
    public void UseWorkEquipmentTimings(Func<DeviceSerialNumber, TimeSpan> processingTime, Func<LoaderSerialNumber, TimeSpan> takeOutTime) =>
        _works.UseTimings(processingTime, takeOutTime);

    /// <summary>照合の確かめのため、仮のステーションか装置に、この入れ物の受け渡しの完了を、ほかの ID で知らせさせる（1回だけ）。</summary>
    public void ReportContainerAs(ContainerId granted, ContainerId reported) => _consumables.ReportContainerAs(granted, reported);

    /// <summary>入庫の知らせと、待っている知らせを止める。</summary>
    public void Dispose()
    {
        _consumables.Dispose();
        _works.Dispose();
    }
}
