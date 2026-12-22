using FlowHub.Map.Contracts;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>
/// 登録した AGV ごとの、交通整理での扱い（docs/domain/traffic.md「コントロールステータス」）。走行（<see cref="AgvTravel"/>）に、
/// コントロールステータス、頼まれた行き先、全台の計画での扱い（障害物にするか、逃がしているか）を合わせて持ち、
/// 「だれが動かすか」「計画でどう扱うか」の決まりを答える。
/// </summary>
/// <remarks>
/// タイマーや、待っている通信への知らせ、公開するイベントの覚えなどの技術的なものは、Application の側で足す。
/// </remarks>
internal class AgvOperation(AgvTravel travel, MotionProfile motion)
{
    public AgvTravel Travel { get; } = travel;

    /// <summary>動きの速さ（AGV の種類の値を変えたら、置き換える）。</summary>
    public MotionProfile Motion { get; set; } = motion;

    /// <summary>コントロールステータス。</summary>
    public ControlStatus Control { get; set; }

    /// <summary>特殊消耗品受け渡しパネルを走れるか。</summary>
    public bool CanTravelSpecialTransfer { get; set; }

    /// <summary>最後に届いた充電残量（%）。起動してから一度も届いていなければ null（メモリにだけ持ち、再起動したら次に届くまでわからない）。</summary>
    public int? BatteryPercent { get; set; }

    /// <summary>最後の充電残量の通知で、AGV が知らせた充電しているか（メモリにだけ持つ）。</summary>
    public AgvChargingReport ChargingReport { get; set; }

    /// <summary>切り離しから切り替える先。位置リセットの完了の通知を受けたら、これに切り替える。再起動しても残す（<see cref="Snapshot"/>）。</summary>
    public ControlStatus? PendingControl { get; set; }

    // ---- 再起動しても戻す写し ----

    /// <summary>
    /// サーバーを再起動しても戻す写し。走行の写し（<see cref="AgvTravel.Snapshot"/>）に、切り離しから切り替える先（<see cref="PendingControl"/>）を足す
    /// （docs/domain/system.md「サーバーを再起動したとき」。2026-12-11 に決定）。
    /// </summary>
    public AgvTravelState Snapshot() => Travel.Snapshot() with { PendingControl = PendingControl };

    /// <summary>起動したときに、残しておいた写しを戻す（作った直後に1回だけ。<see cref="AgvTravel.Restore"/>）。切り離しから切り替える先も戻す。</summary>
    public void Restore(AgvTravelState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        Travel.Restore(state);
        PendingControl = state.PendingControl;
    }

    /// <summary>今の一連の流れの ID（配車からの頼みに付いてきたもの）。</summary>
    public string? CorrelationId { get; set; }

    /// <summary>頼まれた行き先。着いたら null。設定し直すと、着いたときの向きと、逃がした回数も消す（どちらも、行き先と一緒にだけ持つ）。</summary>
    public PanelId? Destination
    {
        get;
        set
        {
            field = value;
            ArrivalHeading = null;
            Escapes = 0;
        }
    }

    /// <summary>マニュアルの行き先で指定された、着いたときの向き。指定がなければ null。</summary>
    public int? ArrivalHeading { get; private set; }

    /// <summary>頼まれた搬送の必要時刻（計画の順番に使う）。搬送のない移動なら null。</summary>
    public DateTimeOffset? NeededBy { get; set; }

    /// <summary>頼まれた順（同じ必要時刻のときの順番に使う）。</summary>
    public long RequestOrder { get; set; }

    /// <summary>行き先への計画の結果。行き先がなければ null。</summary>
    public PlanStatus? PlanStatus { get; private set; }

    /// <summary>
    /// 塞がれていて行けない（<see cref="PlanStatus.Blocked"/>）ときの、塞いでいる AGV（全台の計画が返す）。それ以外のときは空。
    /// 待ちのグラフで、この AGV が待っている相手にする。
    /// </summary>
    public IReadOnlyList<AgvSerialNumber> BlockedBy { get; private set; } = [];

    /// <summary>全台の計画で、待機パネルに寄り道させているか（寄り道を知らせるのは、新しく始まったときだけにするために覚える）。</summary>
    public PlanDetour Detour { get; private set; } = new NoDetour();

    /// <summary>計画の寄り道を覚える。</summary>
    /// <returns>新しく寄り道が始まったか（寄り道していなかった、または別の待機パネルへの寄り道に変わった）。</returns>
    public bool ChangeDetour(PlanDetour detour)
    {
        ArgumentNullException.ThrowIfNull(detour);
        var started = detour is DetourVia { Standby: var standby } && !(Detour is DetourVia { Standby: var before } && before == standby);
        Detour = detour;
        return started;
    }

    /// <summary>行き先への計画の結果を設定する。塞いでいる AGV は、塞がれていて行けないときだけ持つ。</summary>
    public void SetPlanResult(PlanStatus? status, IReadOnlyList<AgvSerialNumber> blockedBy)
    {
        ArgumentNullException.ThrowIfNull(blockedBy);
        PlanStatus = status;
        BlockedBy = status == FlowHub.PathPlanning.Contracts.PlanStatus.Blocked ? [.. blockedBy] : [];
    }

    /// <summary>前の計画で、止まっているので障害物にした（再開したら、計画を立て直す）。</summary>
    public bool WasObstacle { get; set; }

    /// <summary>緊急停止が、設定の時間を過ぎて長引いている（障害物にする）。</summary>
    public bool StoppedLong { get; set; }

    /// <summary>待ちの輪を解くために逃がしている先の待機パネル。逃がしていなければ null。行き先（<see cref="Destination"/>）は変えない。</summary>
    public PanelId? EscapingTo { get; set; }

    /// <summary>今の行き先のあいだに、待ちの輪を解くために逃がした回数（メモリーにだけ持つ）。新しい行き先を頼まれたか、位置リセットしたら 0 に戻す。</summary>
    public int Escapes { get; private set; }

    /// <summary>待ちの輪を解くために、この待機パネルへ逃がし始める。</summary>
    public void StartEscape(PanelId standby)
    {
        EscapingTo = standby;
        Escapes++;
    }

    // ---- だれが動かすか ----

    /// <summary>システムの判断で動かす（オートか割り当て停止）。</summary>
    public bool IsSystemControlled => Control.IsSystemControlled();

    /// <summary>マニュアルで、1つずつの動作で動かしている（行き先がない）。全台の計画では障害物にし、通る順番には従わせない。</summary>
    public bool IsManualStepping => Control == ControlStatus.Manual && Destination is null;

    /// <summary>
    /// 全台の計画の通る順番を待たない：マニュアルで1つずつ動かしている AGV と、待ちの輪を解くために逃がしている AGV（どちらも、予約だけで守る）。
    /// </summary>
    public bool IgnoresPassingOrder => IsManualStepping || EscapingTo is not null;

    /// <summary>マニュアルで、行き先を指定して走らせている。全台の計画で一番先に計画する。</summary>
    public bool IsManualMoving => Control == ControlStatus.Manual && Destination is not null;

    /// <summary>切り離し中で、戻す操作（位置リセット）もまだ受けていない。コマンドを渡さず、全台の計画にも入れない。</summary>
    public bool IsDetachedForGood => Control == ControlStatus.Detached && PendingControl is null;

    /// <summary>マニュアルで、今走らせているもの。行き先があれば行き先へ、なければ、渡したか並べた動作があれば1つずつの動作。</summary>
    public ManualActivity ManualActivity =>
        Control != ControlStatus.Manual ? ManualActivity.None
        : Destination is not null ? ManualActivity.Destination
        : Travel.HasRoute ? ManualActivity.Steps
        : ManualActivity.None;

    /// <summary>ほかのコンテキストに見せる状態。</summary>
    public AgvState State => Travel.Status;

    // ---- 全台の計画での扱い ----

    /// <summary>
    /// 計画で動かせない障害物にする：位置リセット待ち（その間に緊急停止したものも）、異常、緊急停止が長引いた（設定の時間を過ぎた）もの。
    /// 障害物は、予約しているパネル（止まった区間）を塞ぐ。
    /// </summary>
    public bool IsObstacle => Travel.IsAwaitingPositionReset || Travel.Status switch
    {
        AgvState.ResettingPosition or AgvState.Error => true,
        AgvState.EmergencyStopped => StoppedLong,
        AgvState.Unregistered or AgvState.Idle or AgvState.Moving => false,
        _ => throw new InvalidOperationException($"想定していない走行の状態です：{Travel.Status}"),
    };

    /// <summary>計画で動かせない（障害物にする）：システムが動かさない、逃がしている、止まっている。</summary>
    public bool IsFixedInPlan => FleetPlanOrder.IsFixed(FleetPlanOrder.RoleOf(this));

    /// <summary>
    /// 搬送があるか（配車が知らせる）。搬送のある AGV は、行き先に着いて待機中になっても、次の頼み（キャリアを下げる、次の行き先）が来るので、どかさない。
    /// メモリにだけ持つ（再起動したら、配車が割り当てたときに、また知らせる）。
    /// </summary>
    public bool HasTransport { get; set; }

    /// <summary>
    /// 搬送も行き先もなく、通り道を塞いでいたら待機パネルへ動かしてよい状況か。待機中で、キャリアが上がっていて、
    /// 充電ピンのあるパネル（充電中）にいないこと（docs/domain/traffic.md「搬送も移動もない AGV」）。
    /// </summary>
    /// <param name="onChargingPin">今いるパネルに充電ピンがあるか。</param>
    public bool CanBeMovedAside(bool onChargingPin) =>
        !HasTransport && Destination is null && Travel.Status == AgvState.Idle && Travel.Carrier == CarrierState.Raised && !onChargingPin;

    /// <summary>
    /// 行き先があるのに、走る経路を持たずに待機しているか（位置リセットで経路を捨てたあと）。塞がれて待っている AGV も含む。
    /// 計画を立て直せば、また走り出せるかもしれない。
    /// </summary>
    public bool NeedsRoute => Destination is not null && Travel.Status == AgvState.Idle;

    // ---- 行き先 ----

    /// <summary>マニュアルの行き先を、着いたときの向きと一緒に設定する。</summary>
    public void SetManualDestination(PanelId destination, int? arrivalHeading)
    {
        Destination = destination;
        ArrivalHeading = arrivalHeading;
    }

    /// <summary>行き先と、まだ渡していない残りの経路を捨てる。逃がす先と寄り道も忘れる。</summary>
    public void DropDestination()
    {
        Destination = null;
        ForgetEscapeAndDetour();
        SetPlanResult(null, []);
        if (Travel.RemainingSections.Count > 0)
        {
            Travel.SetRoute([]);
        }
    }

    /// <summary>
    /// 経路を取りやめる（搬送の取りやめなど）。行き先と、逃がす先と寄り道を忘れ、まだ渡していない区間と動作コマンドを取り下げる
    /// （予約は、今いるパネルと走っている区間で使うパネルだけを残す。<see cref="AgvTravel.CancelRoute"/>）。
    /// </summary>
    public void CancelRoute()
    {
        DropDestination();
        Travel.CancelRoute();
    }

    /// <summary>
    /// 位置を上書きする（<see cref="AgvTravel.ResetPosition"/>）。上書きできたら、逃がす先と寄り道も忘れる
    /// （AGV は内部の指示を捨て、残りの経路と予約も捨てるので、逃がしている途中ではなくなる）。行き先は保つ。
    /// </summary>
    public PositionResetResult ResetPosition(Pose position)
    {
        var result = Travel.ResetPosition(position, returning: Control == ControlStatus.Detached);
        if (result.Succeeded)
        {
            Escapes = 0; // 人が現物を動かしたので、数え直す
            ForgetEscapeAndDetour();
        }

        return result;
    }

    private void ForgetEscapeAndDetour()
    {
        EscapingTo = null;
        Detour = new NoDetour();
    }
}

/// <summary>AGV からの通知の扱いの読み方。</summary>
internal static class ReportJudgement
{
    /// <summary>
    /// 通知を無視したわけ。受け付けた通知と、ログに残すだけの通知と、異常にした通知（「異常になった」で知らせる）は、無視ではないので null。
    /// </summary>
    public static IgnoredReportReason? IgnoredReasonOf(NotificationOutcome outcome) => outcome switch
    {
        NotificationOutcome.Accepted or NotificationOutcome.Logged or NotificationOutcome.Fault => null,
        NotificationOutcome.Rejected => IgnoredReportReason.Meaningless,
        NotificationOutcome.IgnoredUnexpected => IgnoredReportReason.Unexpected,
        NotificationOutcome.IgnoredDuplicate => IgnoredReportReason.Duplicate,
        NotificationOutcome.IgnoredStale => IgnoredReportReason.Stale,
        NotificationOutcome.IgnoredInError => IgnoredReportReason.InError,
        NotificationOutcome.IgnoredDetached => IgnoredReportReason.Detached,
        _ => throw new InvalidOperationException($"想定していない通知の結果です：{outcome}"),
    };
}
