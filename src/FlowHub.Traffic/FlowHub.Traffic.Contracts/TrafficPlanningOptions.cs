namespace FlowHub.Traffic.Contracts;

/// <summary>
/// 全台の経路の計画の設定。
/// </summary>
public sealed record TrafficPlanningOptions
{
    /// <summary>計画する時間の長さの上限（既定は10分）。目安は、マップの端から端まで走る時間の、およそ5倍。</summary>
    public TimeSpan Horizon { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>止まらない計画ができたあと、改善にかけてよい時間の上限（既定は200ミリ秒）。</summary>
    public TimeSpan ImprovementBudget { get; init; } = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// 互いを塞いで行けない AGV の、寄り道の候補を試してよい時間の上限（計画を始めてから。既定は500ミリ秒）。全台の計画を1秒以内に立て直すため
    /// （docs/domain/system.md「応答時間」）。打ち切ったら、少し休んでから、続きの候補を試し直す。
    /// </summary>
    public TimeSpan DetourBudget { get; init; } = TimeSpan.FromMilliseconds(500);

    /// <summary>緊急停止中の AGV を、障害物にして計画を立て直すまでの時間（既定は1分）。異常の AGV は、すぐに障害物にする。</summary>
    public TimeSpan EmergencyStopReplanDelay { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>
    /// 待ちの輪が続いたら、知らせて計画を立て直すまでの時間（既定は10秒）。立て直してから、1台を待機パネルへ逃がすまでにも使う。
    /// </summary>
    public TimeSpan WaitCycleDelay { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 充電ピンのあるパネルに止まってから、充電していなければ「充電できていない」にするまでの時間（既定は30秒。docs/domain/dispatching.md「充電しているかの見分け方」）。
    /// </summary>
    public TimeSpan ChargeStartGrace { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// AGV から GET も通知も来なくなってから、「通信が切れているおそれ」にするまでの時間（既定は60秒。docs/domain/traffic.md「AGV との通信」）。
    /// </summary>
    public TimeSpan ContactLossAfter { get; init; } = TimeSpan.FromSeconds(60);
}
