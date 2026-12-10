using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Routing.Contracts;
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
}
