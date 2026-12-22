using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Application;

/// <summary>
/// 登録した AGV ごとの情報。交通整理での扱い（<see cref="AgvOperation"/>）に、技術的なもの（タイマー、公開するイベントの覚え、
/// コマンドを待っている通信への知らせ）を足す。読み書きは、交通整理の窓口のロックの中だけで行う。
/// </summary>
internal sealed class AgvEntry(AgvTravel travel, MotionProfile motion) : AgvOperation(travel, motion)
{
    /// <summary>緊急停止が長引いたかを測るタイマー。</summary>
    public ITimer? StopTimer { get; set; }

    /// <summary>充電ピンのあるパネルに止まり始めた時刻（止まっていなければ null）。</summary>
    public DateTimeOffset? ParkedOnChargingPinSince { get; set; }

    /// <summary>充電ピンのあるパネルに止まって決まった時間がたったかを確かめるタイマー。</summary>
    public ITimer? ChargeTimer { get; set; }

    /// <summary>「充電できていない」を知らせたか（解けたら false に戻し、また知らせられるようにする）。</summary>
    public bool ChargeFailedNotified { get; set; }

    /// <summary>最後に GET か通知が来た時刻（起動してから一度も来ていなければ null）。</summary>
    public DateTimeOffset? LastContact { get; set; }

    /// <summary>通信が切れているおそれがあるか（最後に来てから、決めた時間たった）。また来たら false に戻す。</summary>
    public bool ContactMaybeLost { get; set; }

    /// <summary>通信が切れているおそれを見張るタイマー（来るたびにかけ直さず、たったときに最後に来た時刻から数え直す）。</summary>
    public ITimer? ContactTimer { get; set; }

    /// <summary>
    /// 通知の連番の覚え（古い・同じエラーと充電残量を捨てるため）。メモリーにだけ持つ（再起動したら、まだ受けていないところから数える）。
    /// </summary>
    public AgvReportSequences ReportSequences { get; set; } = AgvReportSequences.None;

    /// <summary>処理の中で起きたこと。処理の終わりにイベントとして公開する。</summary>
    public List<Func<EventMetadata, IIntegrationEvent>> PendingEvents { get; } = [];

    /// <summary>
    /// 状態が変わった（渡すコマンドができたかもしれない）ことを、コマンドを取りに来て待っている GET に知らせる。
    /// </summary>
    public TaskCompletionSource Changed { get; private set; } = NewSignal();

    public void NotifyChanged()
    {
        var changed = Changed;
        Changed = NewSignal();
        changed.TrySetResult();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>行き先に着いた：行き先と計画の結果を忘れ、着いたことを知らせる（マニュアルの行き先は知らせない）。</summary>
    public void Arrive()
    {
        var (agv, destination) = (Travel.Id, Destination ?? throw new InvalidOperationException($"{Travel.Id} には行き先がありません。"));
        Destination = null;
        SetPlanResult(null, []);
        if (Control != ControlStatus.Manual)
        {
            PendingEvents.Add(metadata => new AgvArrived(metadata, agv, destination));
        }
    }
}
