using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Domain;

/// <summary>位置リセットの結果。</summary>
internal sealed record PositionResetResult(ReservationResult Reservation)
{
    public bool Succeeded => Reservation.Succeeded;
}

/// <summary>AGV がコマンドを取りに来た（GET）ときの結果。</summary>
/// <param name="Commands">渡すコマンド。なければ空。</param>
/// <param name="Recount">番号を数え直したか。</param>
internal sealed record CommandRequest(IReadOnlyList<AgvCommand> Commands, NumberRecount Recount);

/// <summary>GET の「前回受け取った番号」を見て、コマンドの番号を数え直したか。</summary>
internal abstract record NumberRecount
{
    /// <summary>数え直していない。</summary>
    public static readonly NumberRecount None = new NoNumberRecount();
}

/// <summary>数え直していない。</summary>
internal sealed record NoNumberRecount : NumberRecount;

/// <summary>
/// GET の「前回受け取った番号」が、まだ渡していない番号（今の番号より大きい）だったので、その次から数え直した
/// （docs/domain/traffic.md「コマンドの番号」。DB を戻したときなど）。
/// </summary>
/// <param name="LastIssued">数え直す前の今の番号（最後に付けた番号。まだ付けていなければ 0）。</param>
/// <param name="LastReceived">AGV が知らせてきた、前回受け取った番号。</param>
internal sealed record NumbersRecounted(long LastIssued, long LastReceived) : NumberRecount;

/// <summary>
/// 1台の AGV の走行。コマンドの番号付けと受け渡し、位置の追跡、パネルの予約と解放、通知の照合を受け持つ。
/// </summary>
/// <remarks>
/// コマンドは、AGV が GET で取りに来たときに <see cref="OnCommandRequest"/> で渡す。
/// GET に載っている「前回受信したコマンドの番号」で、AGV がどこまで受け取ったかを判断する。
/// </remarks>
/// <param name="firstNumber">最初に付けるコマンドの番号（再起動したら、保存しておいた続きの番号）。</param>
/// <param name="turnGate">区間を渡す前に、その区間のパネルが自分の番かを確かめる（全台の計画の通る順番）。省略したら、いつも自分の番とする。</param>
/// <param name="motionNumbersKept">区間の番号（動作コマンドの番号）を、直近から何個覚えるか（既定 1000。1 以上）。</param>
internal sealed class AgvTravel(AgvSerialNumber id, PanelReservations reservations, long firstNumber = 1, ITurnGate? turnGate = null, int motionNumbersKept = AgvTravel.DefaultMotionNumbersKept)
{
    /// <summary>区間の番号を、直近から覚える数の既定（docs/domain/traffic.md「動作コマンドの受信の確認」。2026-12-11 に決定）。</summary>
    public const int DefaultMotionNumbersKept = 1000;

    private readonly ITurnGate _turnGate = turnGate ?? AlwaysMyTurn.Instance;

    private const long NoneReceived = -1;

    private readonly List<Outgoing> _outbox = [];
    private readonly List<TravelSection> _remainingSections = [];

    /// <summary>覚えている区間の番号（直近の <see cref="MotionNumbersKept"/> 個。番号は付けた順に大きくなる）。</summary>
    private readonly SortedSet<long> _motionNumbers = [];

    /// <summary>忘れた区間の番号のうち、一番大きいもの（まだ忘れていなければ 0）。これ以下で覚えていない番号の通知は、古い通知として捨てる。</summary>
    private long _forgottenUpTo;

    /// <summary>区間の番号を、直近から何個覚えるか。</summary>
    public int MotionNumbersKept { get; } = motionNumbersKept >= 1 ? motionNumbersKept : throw new ArgumentOutOfRangeException(nameof(motionNumbersKept));

    private long _nextNumber = firstNumber >= 1 ? firstNumber : throw new ArgumentOutOfRangeException(nameof(firstNumber));
    private ActiveMotion? _active;
    private long? _awaitingAlarmClear;
    private long? _awaitingPositionReset;

    /// <summary>これより小さい番号の動作コマンドは、位置リセットで捨てたもの。</summary>
    private long _staleBelow;

    /// <summary>直前に受け付けた完了の通知（重複の見分けに使う）。</summary>
    private StepCompletion? _lastAccepted;

    private bool _error;
    private bool _stopped;

    /// <summary>上げ下げの完了を待っているキャリアのコマンド。なければ null。</summary>
    private AgvCommand? _carrierInFlight;

    /// <summary>緊急停止やエラーで取り下げた、アラームクリアのあとに渡し直すキャリアのコマンド。なければ null。</summary>
    private AgvCommand? _carrierToReissue;

    public AgvSerialNumber Id { get; } = id;

    /// <summary>次に付けるコマンドの番号。</summary>
    public long NextNumber => _nextNumber;

    /// <summary>キャリアの状態。</summary>
    public CarrierState Carrier { get; private set; } = CarrierState.Raised;

    /// <summary>これまでの累計の走行距離（受け付けた前進・後退の距離の合計）。AGV の割り当てに使う。</summary>
    public long CumulativeDistanceMm { get; private set; }

    /// <summary>走り終えていない経路を持っているか。</summary>
    public bool HasRoute => _active is not null || _remainingSections.Count > 0;

    /// <summary>今の姿勢（最後に完了した動作のあとのパネルと向き）。位置がわからなければ null。</summary>
    public Pose? Position { get; private set; }

    public AgvState Status =>
        Position is null ? AgvState.Unregistered
        : _error ? AgvState.Error
        : _stopped ? AgvState.EmergencyStopped
        : _awaitingPositionReset is not null ? AgvState.ResettingPosition
        : _active is not null || _remainingSections.Count > 0 ? AgvState.Moving
        : AgvState.Idle;

    /// <summary>
    /// 位置リセットの完了を待っているか。緊急停止していると <see cref="Status"/> には出ない（緊急停止中が先）が、完了するまでは走らせられない。
    /// </summary>
    public bool IsAwaitingPositionReset => _awaitingPositionReset is not null;

    // ---- 再起動しても戻す写し ----

    /// <summary>
    /// サーバーを再起動しても戻す写し（位置、予約、渡した区間と、その完了の通知を見分けるのに要る覚え、状態の段階、キャリア、待っているコマンド）。
    /// 位置がわからなければ空。
    /// </summary>
    public AgvTravelState Snapshot() =>
        Position is null
            ? AgvTravelState.Empty
            : new AgvTravelState(
                Position,
                ReservedInOrder(),
                _active is { } active ? new ActiveSectionState(active.Number, active.Section, [.. active.Remaining]) : null,
                _staleBelow,
                _lastAccepted is { } last ? new CompletedStep(last.Number, last.Direction, last.Arrived) : null,
                new TravelStageState(
                    _error ? TravelHalt.Error : _stopped ? TravelHalt.EmergencyStopped : TravelHalt.None, _awaitingAlarmClear, _awaitingPositionReset),
                new CarrierMemory(Carrier, _carrierInFlight, _carrierToReissue),
                _outbox.Count == 0 ? [] : [.. _outbox.Select(item => new PendingCommand(item.Command, item.HandedOut, item.WithdrawIfNotReceived, item.ReissueOnWithdraw, item.ReleaseOnWithdraw))]);

    /// <summary>予約しているパネル（ID の順）。写しは、変更のたびに全台ぶんを2回取るので、並べ替えの手間を小さくする。</summary>
    private PanelId[] ReservedInOrder()
    {
        PanelId[] panels = [.. reservations.ReservedBy(Id)];
        Array.Sort(panels, static (a, b) => string.CompareOrdinal(a.Value, b.Value));
        return panels;
    }

    /// <summary>
    /// 起動したときに、残しておいた写しを戻す（作った直後に1回だけ）。渡した区間は走り切ってよい。
    /// 状態の段階（緊急停止中、異常、位置リセット待ち）、キャリア、待っているコマンドは、残したとおりに戻す（待っているコマンドは、次に取りに来たときに渡す）。
    /// 予約は、ほかの AGV がもう予約しているパネルのほかを戻す（DB が食い違っていたときに、先に戻した AGV のままにする）。
    /// </summary>
    /// <exception cref="InvalidOperationException">もう位置がわかっているか、コマンドを用意したあとのとき。</exception>
    public void Restore(AgvTravelState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (Position is not null || _outbox.Count > 0)
        {
            throw new InvalidOperationException($"{Id} はもう動き始めているため、残しておいた走行を戻せません。");
        }

        if (state.Position is null)
        {
            return;
        }

        Position = state.Position;
        foreach (var panel in state.Reserved.Prepend(new PanelId(state.Position.NodeId)).Distinct())
        {
            reservations.TryReserve(Id, [panel]);
        }

        _staleBelow = state.StaleBelow;
        if (state.LastAccepted is { } last)
        {
            _lastAccepted = new StepCompletion(last.Number, last.Direction, last.Arrived);
            RememberMotion(last.Number);
            _nextNumber = Math.Max(_nextNumber, last.Number + 1);
        }

        if (state.Active is { } active)
        {
            RememberMotion(active.Number);
            _nextNumber = Math.Max(_nextNumber, active.Number + 1);
            _active = new ActiveMotion(active.Number, active.Section, [.. active.Remaining]);
        }

        _error = state.Stage.Halt == TravelHalt.Error;
        _stopped = state.Stage.Halt == TravelHalt.EmergencyStopped;
        _awaitingAlarmClear = state.Stage.AwaitingAlarmClear;
        _awaitingPositionReset = state.Stage.AwaitingPositionReset;
        Carrier = state.Carrier.State;
        _carrierInFlight = state.Carrier.InFlight;
        _carrierToReissue = state.Carrier.ToReissue;
        foreach (var pending in state.Pending)
        {
            _outbox.Add(new Outgoing(pending.Command)
            {
                HandedOut = pending.HandedOut,
                WithdrawIfNotReceived = pending.WithdrawIfNotReceived,
                ReissueOnWithdraw = pending.ReissueOnWithdraw,
                ReleaseOnWithdraw = pending.ReleaseOnWithdraw,
            });
            if (pending.Command is MotionCommand)
            {
                RememberMotion(pending.Command.Number);
            }
        }

        // 番号は、残した覚えのどれとも重ならないように、続きから付ける（番号の保存が遅れていても、同じ番号を2回付けない）
        long?[] numbers = [.. state.Pending.Select(p => (long?)p.Command.Number), state.Stage.AwaitingAlarmClear, state.Stage.AwaitingPositionReset,
            state.Carrier.InFlight?.Number, state.Carrier.ToReissue?.Number];
        foreach (var number in numbers.OfType<long>())
        {
            _nextNumber = Math.Max(_nextNumber, number + 1);
        }
    }

    // ---- システムからの操作 ----

    /// <summary>
    /// 位置を上書きする（最初の登録も同じ）。指定のパネルを予約し、ほかの予約と残りの経路を捨て、
    /// まだ渡していないコマンドを取り下げる。完了の通知を受けるまで、出発できない。キャリアの状態は保つ。
    /// 指定のパネルをほかの AGV が予約していたら、何も変えない。
    /// </summary>
    /// <param name="returning">
    /// 切り離した AGV をマップへ戻すところか。人が運び出して置き直しているので、動作中ではない（切り離す前の動作の完了の通知は、もう届かないことがある）。
    /// </param>
    /// <exception cref="InvalidOperationException">AGV が動作中（走行中やキャリアの上げ下げ中）のとき。AGV は動作中に位置リセットを受け取らないため。</exception>
    public PositionResetResult ResetPosition(Pose position, bool returning = false)
    {
        ArgumentNullException.ThrowIfNull(position);
        if (!returning && IsAgvInMotion())
        {
            throw new InvalidOperationException($"{Id} は動作中のため、位置リセットできません。先に緊急停止してください。");
        }

        var panel = new PanelId(position.NodeId);
        var reservation = reservations.TryReserve(Id, [panel]);
        if (!reservation.Succeeded)
        {
            return new PositionResetResult(reservation);
        }

        ReleaseAllExcept(panel);
        WithdrawPending(reissueLater: false);
        _remainingSections.Clear();
        _active = null;

        // AGV は指示を破棄する。上げ下げの途中で止まっていたキャリアは、下がっているとして扱う
        if (Carrier is CarrierState.Lowering or CarrierState.Raising)
        {
            Carrier = CarrierState.Lowered;
        }

        _carrierInFlight = null;
        _carrierToReissue = null;
        _awaitingAlarmClear = null;
        _lastAccepted = null;
        _error = false;
        _stopped = false;
        Position = position;

        var command = Enqueue(number => new PositionResetCommand(number, position));
        _awaitingPositionReset = command.Number;
        _staleBelow = command.Number; // これより前の動作コマンドは、AGV が破棄する

        return new PositionResetResult(reservation);
    }

    /// <summary>
    /// 走る経路（まだ渡していない区間）を決める。走っている間でも、まだ渡していない区間は入れ替えられる。
    /// 経路は、渡した区間を終えた姿勢（<see cref="PlanningStart"/>）から始める。空なら、これ以上は走らない。
    /// 区間は、自分の番で、その区間のパネルを予約できたときに、1つずつ渡す。
    /// </summary>
    /// <remarks>
    /// 入れ替えるだけで、次の区間は渡さない（全台の経路を入れ替えてから、<see cref="TryDispatchNext"/> で渡すため）。
    /// 渡す前に取り下げた区間のぶんの予約が残っていて、新しい経路で通らないなら、外す（使わないパネルを塞ぎ続けないように）。
    /// </remarks>
    public void SetRoute(IReadOnlyList<TravelSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        if (Position is null || _awaitingPositionReset is not null)
        {
            throw new InvalidOperationException($"{Id} は位置がわからないため、経路を決められません。");
        }

        if (sections.Count > 0 && Carrier != CarrierState.Raised)
        {
            throw new InvalidOperationException($"{Id} はキャリアが上がっていないため、走らせられません。");
        }

        if (sections.Count > 0 && sections[0].Panels[0].Value != PlanningStart.NodeId)
        {
            throw new ArgumentException($"経路が {Id} の渡した区間を終えたパネル（{PlanningStart.NodeId}）から始まっていません。", nameof(sections));
        }

        _remainingSections.Clear();
        _remainingSections.AddRange(sections);
        ReleaseUnused();
    }

    /// <summary>まだ渡していない区間を捨てる（渡した区間はそのまま）。位置がわからないときや、位置リセットを待っているときも呼べる。</summary>
    public void DropRemainingRoute()
    {
        _remainingSections.Clear();
        if (Position is not null && _awaitingPositionReset is null)
        {
            ReleaseUnused();
        }
    }

    /// <summary>
    /// 区間を1つ、まだ渡していない区間の後ろに足す（マニュアルの1つずつの動作を並べる）。渡すのは <see cref="TryDispatchNext"/>。
    /// 区間は、並べた区間を終えた姿勢（<see cref="RouteEnd"/>）から始める。
    /// </summary>
    public void AppendSection(TravelSection section)
    {
        ArgumentNullException.ThrowIfNull(section);
        if (Position is null || _awaitingPositionReset is not null)
        {
            throw new InvalidOperationException($"{Id} は位置がわからないため、走らせられません。");
        }

        if (Carrier != CarrierState.Raised)
        {
            throw new InvalidOperationException($"{Id} はキャリアが上がっていないため、走らせられません。");
        }

        if (section.Panels[0].Value != RouteEnd.NodeId)
        {
            throw new ArgumentException($"区間が {Id} の並べた区間を終えたパネル（{RouteEnd.NodeId}）から始まっていません。", nameof(section));
        }

        _remainingSections.Add(section);
    }

    /// <summary>
    /// 経路を取りやめる（搬送の取りやめなど）。まだ渡していない区間と動作コマンドを取り下げ、AGV に渡した動作コマンドを終えたところで止まる。
    /// 渡したが受け取っていなかった動作コマンドは、次に取りに来たときに取り下げる。今いるパネルと、走っている区間で使うパネル以外の予約を外す。
    /// </summary>
    public void CancelRoute()
    {
        _remainingSections.Clear();
        foreach (var item in _outbox.Where(item => item.Command is MotionCommand).ToArray())
        {
            if (item.HandedOut)
            {
                item.WithdrawIfNotReceived = true;
                item.ReissueOnWithdraw = false;
                item.ReleaseOnWithdraw = true;
            }
            else
            {
                _outbox.Remove(item);
                OnWithdrawn(item, reissueLater: false);
            }
        }

        ReleaseUnused();
    }

    /// <summary>今いるパネルと、これから通るパネル以外の予約を外す。異常のときは、本当にどこにいるかわからないので、位置リセットまで外さない。</summary>
    private void ReleaseUnused()
    {
        if (_error)
        {
            return;
        }

        var keep = RemainingPanels();
        keep.Add(new PanelId(Position!.NodeId));
        foreach (var panel in reservations.ReservedBy(Id).Where(panel => !keep.Contains(panel)).ToArray())
        {
            reservations.Release(Id, panel);
        }
    }

    /// <summary>並べた区間をすべて終えたあとの姿勢（なければ <see cref="PlanningStart"/>）。</summary>
    public Pose RouteEnd => _remainingSections.Count > 0 ? _remainingSections[^1].End : PlanningStart;

    /// <summary>渡した区間を走っているか（まだ完了の通知を受けていない動作がある）。</summary>
    public bool HasActiveSection => _active is not null;

    /// <summary>
    /// これから使うパネルの並び（今いるパネル、渡した区間の残り、まだ渡していない区間の順）。続けて同じパネルは1つにまとめる。
    /// 位置がわからなければ null。全台の計画の通る順番で、そのパネルをまだ使うか（あと何回使うか）を数えるのに使う。
    /// </summary>
    public IReadOnlyList<PanelId>? RemainingRoutePanels
    {
        get
        {
            if (Position is null)
            {
                return null;
            }

            var panels = new List<PanelId> { new(Position.NodeId) };
            void Add(PanelId panel)
            {
                if (panels[^1] != panel)
                {
                    panels.Add(panel);
                }
            }

            foreach (var step in CommittedCommands)
            {
                if (step is ForwardCommand forward)
                {
                    Add(forward.To);
                }
                else if (step is BackwardCommand backward)
                {
                    Add(backward.To);
                }
            }

            foreach (var panel in _remainingSections.SelectMany(section => section.Panels))
            {
                Add(panel);
            }

            return panels;
        }
    }

    /// <summary>計画を始める姿勢（渡した区間を終えたあと。走っていなければ今の位置）。</summary>
    public Pose PlanningStart => _active?.Section.End ?? Position ?? throw new InvalidOperationException($"{Id} は位置がわかりません。");

    /// <summary>渡した区間のうち、まだ終えていない動作（取り消せない）。</summary>
    public IReadOnlyList<TravelCommand> CommittedCommands => _active?.Remaining ?? [];

    /// <summary>
    /// 渡した指示（走る、キャリアを上げ下げする）を、まだ終えていないか。渡す前に取り下げて、アラームクリアのあとに渡し直すキャリアの指示も含む。
    /// </summary>
    public bool HasUnfinishedCommands => CommittedCommands.Count > 0 || _carrierInFlight is not null || _carrierToReissue is not null;

    /// <summary>まだ渡していない区間。</summary>
    public IReadOnlyList<TravelSection> RemainingSections => _remainingSections;

    /// <summary>
    /// 次の区間を渡してもらうのを待っているなら、その区間のパネル（区間を走っておらず、止まっておらず、キャリアが上がっていて、
    /// まだ渡していない区間があるとき）。待っていなければ空。待ちのグラフで、だれを待っているかを調べるのに使う。
    /// </summary>
    public IReadOnlyList<PanelId> WaitingPanels => CanDispatch ? _remainingSections[0].Panels : [];

    private bool CanDispatch =>
        _active is null && _remainingSections.Count > 0 && !_stopped && !_error && Carrier == CarrierState.Raised && _awaitingPositionReset is null;

    /// <summary>
    /// 次の区間を渡せるなら渡す。区間を走っておらず、止まっておらず、キャリアが上がっていて、
    /// その区間のパネルが自分の番で、予約できたときだけ渡す。
    /// </summary>
    /// <returns>渡したら true。</returns>
    public bool TryDispatchNext()
    {
        if (!CanDispatch)
        {
            return false;
        }

        var panels = _remainingSections[0].Panels;
        if (!_turnGate.IsMyTurn(Id, panels) || !reservations.TryReserve(Id, panels).Succeeded)
        {
            return false;
        }

        DispatchNextSection();
        return true;
    }

    /// <summary>
    /// キャリアを下げる。受け渡しパネルにいて、待機中で、キャリアが上がっているときだけ出せる。
    /// </summary>
    /// <param name="currentPanel">今いるパネル（マップから）。</param>
    /// <param name="heightMm">下げる高さ（マップの設定から）。設定されていなければ null で、AGV が測定する。</param>
    public void LowerCarrier(Panel currentPanel, int? heightMm)
    {
        ArgumentNullException.ThrowIfNull(currentPanel);
        if (Status != AgvState.Idle || Carrier != CarrierState.Raised)
        {
            throw new InvalidOperationException($"{Id} は待機中でキャリアが上がっているときでないと、キャリアを下げられません（今の状態：{Status}、キャリア：{Carrier}）。");
        }

        if (currentPanel.Id.Value != Position!.NodeId)
        {
            throw new ArgumentException($"{currentPanel.Id} は {Id} の今いるパネル（{Position.NodeId}）ではありません。", nameof(currentPanel));
        }

        if (currentPanel.Type is not (PanelType.Transfer or PanelType.SpecialTransfer))
        {
            throw new InvalidOperationException($"{currentPanel.Id} は受け渡しパネルでないため、キャリアを下げられません。");
        }

        // 特殊消耗品受け渡しパネルでは、キャリアを下ろす角度を向いているときだけ下げられる
        if (currentPanel.Type == PanelType.SpecialTransfer && (currentPanel.CarrierLoweringHeading as LoweringHeadingAt)?.Heading.Degrees != Position.Heading)
        {
            throw new InvalidOperationException($"{Id} は特殊消耗品受け渡しパネル {currentPanel.Id} のキャリアを下ろす角度（{(currentPanel.CarrierLoweringHeading as LoweringHeadingAt)?.Heading.Degrees}度）を向いていないため、キャリアを下げられません（今の向き：{Position.Heading}度）。");
        }

        IssueCarrierCommand(number => new LowerCarrierCommand(number, heightMm));
    }

    /// <summary>
    /// キャリアを上げる。待機中で、キャリアが下がっているときだけ出せる（緊急停止中はアラームクリア、異常のときは位置リセットのあと）。
    /// </summary>
    public void RaiseCarrier()
    {
        if (Status != AgvState.Idle || Carrier != CarrierState.Lowered)
        {
            throw new InvalidOperationException($"{Id} は待機中でキャリアが下がっているときでないと、キャリアを上げられません（今の状態：{Status}、キャリア：{Carrier}）。");
        }

        IssueCarrierCommand(number => new RaiseCarrierCommand(number));
    }

    /// <summary>
    /// 緊急停止する。予約は保ち、まだ渡していないコマンドを取り下げる（アラームクリアのあとに渡し直す）。
    /// </summary>
    public void EmergencyStop()
    {
        if (Status == AgvState.Unregistered)
        {
            throw new InvalidOperationException($"{Id} は位置がわからないため、緊急停止を送れません。");
        }

        WithdrawPending(reissueLater: true);
        if (!_error)
        {
            _stopped = true; // 異常のときは、異常のまま
        }

        _awaitingAlarmClear = null; // 前のアラームクリアの完了が、あとから届いても、この緊急停止を解かない（予期しない通知として無視する）
        Enqueue(number => new EmergencyStopCommand(number));
    }

    /// <summary>
    /// アラームクリアする。完了の通知を受けるまでは、緊急停止中のまま。
    /// </summary>
    public void ClearAlarm()
    {
        if (Status != AgvState.EmergencyStopped)
        {
            throw new InvalidOperationException($"{Id} は緊急停止中でないため、アラームクリアできません（今の状態：{Status}）。");
        }

        _awaitingAlarmClear = Enqueue(number => new AlarmClearCommand(number)).Number;
    }

    // ---- AGV からのリクエストと通知 ----

    /// <summary>
    /// AGV がコマンドを取りに来た（GET）。渡すコマンドと、番号を数え直したかを返す。
    /// </summary>
    /// <param name="lastReceived">AGV が前回受信したコマンドの番号。再起動や初めて動かすときは -1。</param>
    public CommandRequest HandleCommandRequest(long lastReceived)
    {
        // まだ渡していない番号（今の番号より大きい）が載ってきたら、その次から数え直す。数え直さないと、
        // まだ渡していないコマンドを「受け取った」とみなして捨て続け、だまって止まるため
        var recount = lastReceived >= _nextNumber ? RecountFrom(lastReceived) : NumberRecount.None;
        return new CommandRequest(TakeCommands(lastReceived), recount);
    }

    /// <summary>
    /// 番号を、AGV が前回受け取った番号の次から数え直す。用意したがまだ一度も渡していないコマンドには、数え直した番号を順に付け直す。
    /// 一度でも渡したコマンドは、番号を変えずに、受け取ったとみなす（同じコマンドを2回渡さない。基本の原則3）。
    /// </summary>
    private NumbersRecounted RecountFrom(long lastReceived)
    {
        var recounted = new NumbersRecounted(LastIssued: _nextNumber - 1, LastReceived: lastReceived);
        _nextNumber = lastReceived + 1;
        foreach (var item in _outbox.Where(item => !item.HandedOut))
        {
            var before = item.Command.Number;
            var after = _nextNumber++;
            item.Renumber(after);
            if (_motionNumbers.Remove(before))
            {
                _motionNumbers.Add(after);
            }

            if (_active is not null && _active.Number == before)
            {
                _active = _active with { Number = after };
            }

            if (_carrierInFlight is not null && _carrierInFlight.Number == before)
            {
                _carrierInFlight = item.Command;
            }

            _awaitingAlarmClear = _awaitingAlarmClear == before ? after : _awaitingAlarmClear;
            _awaitingPositionReset = _awaitingPositionReset == before ? after : _awaitingPositionReset;
            _staleBelow = _staleBelow == before ? after : _staleBelow;
        }

        return recounted;
    }

    private List<AgvCommand> TakeCommands(long lastReceived)
    {
        if (lastReceived == NoneReceived)
        {
            return OnRequestWithoutHistory();
        }

        foreach (var item in _outbox.ToArray())
        {
            if (item.Command.Number <= lastReceived)
            {
                _outbox.Remove(item); // 受け取った
            }
            else if (item.WithdrawIfNotReceived)
            {
                _outbox.Remove(item); // 受け取っていなかったので、取り下げる
                OnWithdrawn(item, item.ReissueOnWithdraw);
                if (item.ReleaseOnWithdraw)
                {
                    ReleaseUnused();
                }
            }
        }

        return HandOut(_outbox);
    }

    /// <summary>
    /// 再起動した AGV（または初めて動かす AGV）からの GET。走りかけの動作コマンドは渡し直さず、位置リセットだけを渡す。
    /// </summary>
    private List<AgvCommand> OnRequestWithoutHistory()
    {
        // 位置リセットの前に再起動した：残りの指示を忘れたので、予約を保ったまま位置リセットを待つ
        if (Position is not null && _awaitingPositionReset is null)
        {
            _error = true;
        }

        _outbox.RemoveAll(item => item.Command is not PositionResetCommand);
        return HandOut(_outbox);
    }

    /// <summary>
    /// 再起動した AGV からの、位置を取得するリクエスト。最後に把握していた位置をそのまま返す。
    /// </summary>
    public Pose? OnPositionRequest() => Position;

    /// <summary>
    /// 前進・後退の完了の通知（十字の検出、または行き止まりのパネルへの到着）。
    /// </summary>
    public NotificationOutcome OnMoveCompleted(long number, MoveDirection direction, PanelId arrived) =>
        OnStepCompleted(new StepCompletion(number, direction, arrived));

    /// <summary>
    /// 回転の完了の通知。角度の誤差は AGV の制御の責務なので、角度は照合せず、向きは指示した角度にする。
    /// </summary>
    public NotificationOutcome OnRotationCompleted(long number, int reportedHeading)
    {
        _ = reportedHeading; // 照合しない
        return OnStepCompleted(new StepCompletion(number, Direction: null, Arrived: null));
    }

    /// <summary>
    /// キャリアが下がった通知。
    /// </summary>
    public NotificationOutcome OnCarrierLowered(long number) =>
        CompleteCarrier<LowerCarrierCommand>(number, CarrierState.Lowering, CarrierState.Lowered);

    /// <summary>
    /// キャリアが上がった通知。
    /// </summary>
    public NotificationOutcome OnCarrierRaised(long number) =>
        CompleteCarrier<RaiseCarrierCommand>(number, CarrierState.Raising, CarrierState.Raised);

    /// <summary>
    /// AGV が測定したキャリアの高さの通知。高さを入れずに下げるコマンドを出したときだけ受け付ける（高さの保存は呼び出す側）。
    /// </summary>
    public NotificationOutcome OnCarrierHeightMeasured(long number, int heightMm)
    {
        _ = heightMm; // 保存はマップの設定の役割
        return _carrierInFlight is LowerCarrierCommand { HeightMm: null } lower && lower.Number == number
            ? NotificationOutcome.Accepted
            : NotificationOutcome.IgnoredUnexpected;
    }

    /// <summary>
    /// アラームクリアの完了の通知。緊急停止中に取り下げたキャリアのコマンドや、用意できなかった次の区間があれば、ここで用意する。
    /// </summary>
    public NotificationOutcome OnAlarmCleared(long number)
    {
        if (_awaitingAlarmClear != number)
        {
            return NotificationOutcome.IgnoredUnexpected;
        }

        _awaitingAlarmClear = null;
        _stopped = false;
        ReleaseUnused(); // 渡す前に取り下げた区間を、サーバーの再起動で忘れていたら、その予約が残っている

        if (_carrierToReissue is { } carrier)
        {
            _carrierToReissue = null;
            _remainingSections.Clear(); // 止まっているあいだに求めた経路は、キャリアが上がっている前提のもの。上げてから求め直す（残すと、走行中のままになる）
            ReleaseUnused();
            IssueCarrierCommand(n => carrier switch
            {
                LowerCarrierCommand lower => new LowerCarrierCommand(n, lower.HeightMm),
                RaiseCarrierCommand => new RaiseCarrierCommand(n),
                _ => throw new InvalidOperationException($"キャリアのコマンドではありません：{carrier}"),
            });
        }
        else if (_active is null && _remainingSections.Count > 0 && !_error)
        {
            TryDispatchNext();
        }

        return NotificationOutcome.Accepted;
    }

    /// <summary>
    /// 位置リセットの完了の通知。
    /// </summary>
    /// <summary>その番号の位置リセットの完了を待っているか（受け付ける前に、ほかに残すものを残すため。状態は変えない）。</summary>
    public bool AwaitsPositionReset(long number) => _awaitingPositionReset == number;

    public NotificationOutcome OnPositionResetCompleted(long number)
    {
        if (_awaitingPositionReset != number)
        {
            return NotificationOutcome.IgnoredUnexpected;
        }

        _awaitingPositionReset = null;
        return NotificationOutcome.Accepted;
    }

    /// <summary>
    /// AGV からのエラーの通知。エラーを出した AGV は止まっている。
    /// 位置がずれた可能性があれば「異常」、なければ「緊急停止中」にし、まだ渡していないコマンドを取り下げる。
    /// </summary>
    public NotificationOutcome OnAgvError(AgvReportedError kind)
    {
        if (Position is null)
        {
            return NotificationOutcome.Logged;
        }

        if (kind.MayShiftPosition())
        {
            WithdrawPending(reissueLater: false);
            _error = true;
        }
        else
        {
            WithdrawPending(reissueLater: true);
            if (!_error)
            {
                _stopped = true;
            }

            _awaitingAlarmClear = null; // 緊急停止と同じく、前のアラームクリアの完了が、あとから届いても、この停止を解かない
        }

        return NotificationOutcome.Accepted;
    }

    // ---- 完了の通知の照合 ----

    private NotificationOutcome OnStepCompleted(StepCompletion completion)
    {
        var number = completion.Number;
        if (number <= 0 || number >= _nextNumber)
        {
            return NotificationOutcome.Rejected; // 送っていない番号
        }

        if (!_motionNumbers.Contains(number))
        {
            // 覚えている範囲より古い番号は、もう動作コマンドだったかわからないので、古い通知として捨てる（ログだけ）。
            // 覚えている範囲の中なら、動作コマンドでない番号として受け付けない
            return number <= _forgottenUpTo ? NotificationOutcome.IgnoredStale : NotificationOutcome.Rejected;
        }

        if (number < _staleBelow)
        {
            return NotificationOutcome.IgnoredStale;
        }

        if (completion == _lastAccepted || _active is null || number != _active.Number)
        {
            return NotificationOutcome.IgnoredDuplicate; // 直前と同じ通知、または走り終えた動作コマンドへの通知
        }

        var remaining = _active.Remaining;
        if (completion.Matches(remaining[0]))
        {
            Accept(completion, skip: 0);
            return NotificationOutcome.Accepted;
        }

        if (_error)
        {
            // 異常のときは、先の動作と中身が合えば、手前の動作も完了したものとみなして受け付ける
            var index = remaining.FindIndex(completion.Matches);
            if (index < 0)
            {
                return NotificationOutcome.IgnoredInError;
            }

            Accept(completion, skip: index);
            return NotificationOutcome.Accepted;
        }

        EnterFault();
        return NotificationOutcome.Fault;
    }

    private void Accept(StepCompletion completion, int skip)
    {
        var remaining = _active!.Remaining;
        var completed = remaining.Take(skip + 1).ToArray(); // 手前の動作も完了したとみなす
        remaining.RemoveRange(0, skip + 1);
        var step = completed[^1];
        _lastAccepted = completion;
        CumulativeDistanceMm += completed.Sum(DistanceOf);

        var left = new PanelId(Position!.NodeId);
        Position = step switch
        {
            RotateCommand rotate => new Pose(Position.NodeId, rotate.Heading),
            FreeRotateCommand free => new Pose(Position.NodeId, free.Heading),
            RotateSpecialCommand special => new Pose(Position.NodeId, special.Heading),
            ForwardCommand or BackwardCommand => new Pose(completion.Arrived!.Value, Position.Heading),
            _ => throw new InvalidOperationException($"想定していない走行のコマンドです：{step}"),
        };

        // 異常のときは予約を保つ。渡した指示（取り消せない）の残りでもう一度通るパネルも保つ。
        // まだ渡していない区間で通るパネルは手放し、その区間を渡すときに予約し直す（寄り道した AGV が、通路を塞ぎ続けないように）
        var current = new PanelId(Position.NodeId);
        if (!_error && left != current && !PanelsOf(remaining).Contains(left))
        {
            reservations.Release(Id, left);
        }

        if (remaining.Count == 0)
        {
            FinishSection();
        }
    }

    /// <summary>
    /// 区間の最後の動作を終えた。次の区間を用意するか、経路を走り終える。止まっているときは、次の区間を用意しない。
    /// </summary>
    private void FinishSection()
    {
        _active = null;
        if (_remainingSections.Count > 0)
        {
            TryDispatchNext();
            return;
        }

        if (!_error)
        {
            ReleaseAllExcept(new PanelId(Position!.NodeId));
        }
    }

    /// <summary>
    /// 食い違う通知を受けた。緊急停止を用意して「異常」にする。予約は保つ。
    /// </summary>
    private void EnterFault()
    {
        _error = true;
        WithdrawPending(reissueLater: false);
        Enqueue(number => new EmergencyStopCommand(number));
    }

    // ---- キャリア ----

    private void IssueCarrierCommand(Func<long, AgvCommand> create)
    {
        var command = Enqueue(create);
        _carrierInFlight = command;
        Carrier = command is LowerCarrierCommand ? CarrierState.Lowering : CarrierState.Raising;
    }

    private NotificationOutcome CompleteCarrier<TCommand>(long number, CarrierState moving, CarrierState done)
        where TCommand : AgvCommand
    {
        if (_carrierInFlight is not TCommand || _carrierInFlight.Number != number || Carrier != moving)
        {
            return NotificationOutcome.IgnoredUnexpected;
        }

        // 完了の通知が届いたので、AGV が受け取ったことは確かめられた（取り下げの対象から外す）
        _outbox.RemoveAll(item => item.Command.Number == number);
        _carrierInFlight = null;
        Carrier = done;
        return NotificationOutcome.Accepted;
    }

    /// <summary>
    /// AGV が動作中（走行中、またはキャリアの上げ下げ中）か。止まっているとき、まだ渡していないコマンドだけのときは動作中ではない。
    /// </summary>
    private bool IsAgvInMotion() =>
        !_stopped && !_error
        && ((_active is not null && MayHaveReceived(_active.Number))
            || (_carrierInFlight is not null && MayHaveReceived(_carrierInFlight.Number)));

    /// <summary>
    /// AGV がそのコマンドを受け取ったかもしれないか（一度でもレスポンスで渡したか）。
    /// </summary>
    private bool MayHaveReceived(long number) =>
        !_outbox.Any(item => item.Command.Number == number && !item.HandedOut);

    // ---- コマンドの用意と受け渡し ----

    private void DispatchNextSection()
    {
        var section = _remainingSections[0];
        _remainingSections.RemoveAt(0);

        var command = (MotionCommand)Enqueue(number => new MotionCommand(number, section.Commands));
        RememberMotion(command.Number);
        _active = new ActiveMotion(command.Number, section, [.. section.Commands]);
    }

    /// <summary>区間の番号を覚える。覚える数を超えたら、一番古い番号を忘れる。</summary>
    private void RememberMotion(long number)
    {
        _motionNumbers.Add(number);
        while (_motionNumbers.Count > MotionNumbersKept)
        {
            var oldest = _motionNumbers.Min;
            _motionNumbers.Remove(oldest);
            _forgottenUpTo = Math.Max(_forgottenUpTo, oldest);
        }
    }

    private AgvCommand Enqueue(Func<long, AgvCommand> create)
    {
        var command = create(_nextNumber++);
        _outbox.Add(new Outgoing(command));
        return command;
    }

    private static List<AgvCommand> HandOut(List<Outgoing> items)
    {
        foreach (var item in items)
        {
            item.HandedOut = true;
        }

        return items.Select(item => item.Command).ToList();
    }

    /// <summary>
    /// まだ AGV に渡していない動作コマンドとキャリアのコマンドとアラームクリアを取り下げる。渡したばかりで受け取ったかわからないものは、
    /// 次の GET で受け取っていなかったとわかったときに取り下げる。アラームクリアは渡し直さない（前の停止を人が確かめたもので、次の停止を解いてよいとは限らない）。
    /// </summary>
    /// <param name="reissueLater">取り下げたものを、アラームクリアのあとに渡し直すか。</param>
    private void WithdrawPending(bool reissueLater)
    {
        var withdrawable = _outbox
            .Where(item => item.Command is MotionCommand or LowerCarrierCommand or RaiseCarrierCommand or AlarmClearCommand)
            .ToArray();

        foreach (var item in withdrawable)
        {
            if (item.HandedOut)
            {
                item.WithdrawIfNotReceived = true;
                item.ReissueOnWithdraw = reissueLater;
            }
            else
            {
                _outbox.Remove(item);
                OnWithdrawn(item, reissueLater);
            }
        }
    }

    /// <summary>
    /// 取り下げたコマンドの後始末。区間なら経路に戻し、キャリアのコマンドなら元の状態に戻す。
    /// </summary>
    private void OnWithdrawn(Outgoing item, bool reissueLater)
    {
        if (item.Command is MotionCommand)
        {
            if (_active is not null && _active.Number == item.Command.Number)
            {
                if (reissueLater)
                {
                    _remainingSections.Insert(0, _active.Section);
                }
                else
                {
                    // 残りの経路は、取り下げた区間を終えた姿勢から求めてある。今の姿勢には合わないので捨てる（呼ぶ側が求め直す）
                    _remainingSections.Clear();
                }

                _active = null;
            }

            return;
        }

        if (_carrierInFlight is null || _carrierInFlight.Number != item.Command.Number)
        {
            return;
        }

        Carrier = item.Command is LowerCarrierCommand ? CarrierState.Raised : CarrierState.Lowered;
        _carrierInFlight = null;
        if (reissueLater)
        {
            _carrierToReissue = item.Command;
        }
    }

    /// <summary>
    /// これから通るパネル（走っている動作コマンドの残りと、まだ用意していない区間）。
    /// </summary>
    private HashSet<PanelId> RemainingPanels()
    {
        var panels = PanelsOf(_active?.Remaining ?? []);
        panels.UnionWith(_remainingSections.SelectMany(s => s.Panels));
        return panels;
    }

    /// <summary>動作の並びが、これから入るパネル。</summary>
    private static HashSet<PanelId> PanelsOf(IEnumerable<TravelCommand> steps)
    {
        var panels = new HashSet<PanelId>();
        foreach (var step in steps)
        {
            if (step is ForwardCommand forward)
            {
                panels.Add(forward.To);
            }
            else if (step is BackwardCommand backward)
            {
                panels.Add(backward.To);
            }
        }

        return panels;
    }

    /// <summary>
    /// 動作で走る距離。回転なら 0。
    /// </summary>
    private static long DistanceOf(TravelCommand step) => step switch
    {
        ForwardCommand forward => forward.DistanceMm,
        BackwardCommand backward => backward.DistanceMm,
        RotateCommand or FreeRotateCommand or RotateSpecialCommand => 0,
        _ => throw new InvalidOperationException($"想定していない走行のコマンドです：{step}"),
    };

    private void ReleaseAllExcept(PanelId keep)
    {
        foreach (var panel in reservations.ReservedBy(Id).Where(p => p != keep))
        {
            reservations.Release(Id, panel);
        }
    }

    /// <summary>
    /// 渡すために用意したコマンド。
    /// </summary>
    private sealed class Outgoing(AgvCommand command)
    {
        public AgvCommand Command { get; private set; } = command;

        /// <summary>番号を付け直す（番号を数え直したとき。まだ一度も渡していないコマンドだけ）。</summary>
        public void Renumber(long number) => Command = Command with { Number = number };

        /// <summary>レスポンスで AGV に渡したか（受け取ったかどうかは、次の GET でわかる）。</summary>
        public bool HandedOut { get; set; }

        /// <summary>次の GET で受け取っていなかったとわかったら取り下げるか。</summary>
        public bool WithdrawIfNotReceived { get; set; }

        /// <summary>取り下げたとき、アラームクリアのあとに渡し直すか。</summary>
        public bool ReissueOnWithdraw { get; set; }

        /// <summary>取り下げたとき、使わなくなったパネルの予約を外すか（経路を取りやめたとき）。</summary>
        public bool ReleaseOnWithdraw { get; set; }
    }

    /// <summary>
    /// AGV が走っている動作コマンドと、まだ完了の通知を受けていない動作。
    /// </summary>
    private sealed record ActiveMotion(long Number, TravelSection Section, List<TravelCommand> Remaining);

    /// <summary>
    /// 1つの動作の完了の通知。前進・後退なら向きと着いたパネル、回転なら両方 null。
    /// </summary>
    private sealed record StepCompletion(long Number, MoveDirection? Direction, PanelId? Arrived)
    {
        public bool Matches(TravelCommand step) => step switch
        {
            ForwardCommand forward => Direction == MoveDirection.Forward && Arrived == forward.To,
            BackwardCommand backward => Direction == MoveDirection.Backward && Arrived == backward.To,
            RotateCommand or FreeRotateCommand or RotateSpecialCommand => Direction is null,
            _ => throw new InvalidOperationException($"想定していない走行のコマンドです：{step}"),
        };
    }
}

/// <summary>
/// 区間を渡す前に、その区間のパネルが自分の番か（全台の計画の通る順番で、自分より先に通る予定の AGV が通り終えているか）を確かめる。
/// </summary>
internal interface ITurnGate
{
    bool IsMyTurn(AgvSerialNumber agv, IReadOnlyList<PanelId> panels);
}

/// <summary>自分の番かの判断を、関数で決める。</summary>
internal sealed class DelegateTurnGate(Func<AgvSerialNumber, IReadOnlyList<PanelId>, bool> isMyTurn) : ITurnGate
{
    public bool IsMyTurn(AgvSerialNumber agv, IReadOnlyList<PanelId> panels) => isMyTurn(agv, panels);
}

/// <summary>いつも自分の番とする（全台の計画を使わないとき）。</summary>
internal sealed class AlwaysMyTurn : ITurnGate
{
    public static readonly AlwaysMyTurn Instance = new();

    public bool IsMyTurn(AgvSerialNumber agv, IReadOnlyList<PanelId> panels) => true;
}
