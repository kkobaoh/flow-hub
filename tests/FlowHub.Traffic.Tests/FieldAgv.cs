using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 現場にある、現物の AGV。システムの中の覚えとは別に、本当にいる場所と、受け取った残りの指示を持つ（docs/agv-protocol.md のとおりに動く）。
/// </summary>
/// <remarks>
/// 緊急停止やエラーで止まったら、残りの指示を持ったまま待ち、アラームクリアで続きを再開する。位置リセットで、指示を捨てる。
/// 再起動すると、指示と番号を忘れる（パネルの間や、キャリアの上げ下げの途中で止まることもある）。
/// </remarks>
internal sealed class FieldAgv(AgvSerialNumber id, string panel, int heading, ExhaustiveRouter router, Action<bool, string> require)
{
    private readonly Queue<FieldWork> _steps = [];

    /// <summary>今のマップでできる動き（マップを差し替えたら替える。受け取り済みの指示は、受け取ったときのマップのまま走る）。</summary>
    private ExhaustiveRouter _router = router;
    private long _sequence;

    /// <summary>AGV が覚えている位置（位置リセットで教わり、動いた分だけ変える）。本当の位置とずれたまま走ると、違うところへ行く。</summary>
    private (string Panel, int Heading) _believed = (panel, heading);

    /// <summary>先頭のキャリアの上げ下げを、もう始めたか。</summary>
    private bool _carrierStarted;

    /// <summary>違うパネルに着いたと知らせて、緊急停止が来るのを待っているか。</summary>
    private bool _awaitingStop;

    /// <summary>前回までに受け取ったコマンドの、一番大きい番号（再起動しても残す。同じ指示を2回受け取っていないかを確かめるため）。</summary>
    private long _largestReceived = -1;

    public AgvSerialNumber Id { get; } = id;

    public string Panel { get; private set; } = panel;

    public int Heading { get; private set; } = heading;

    /// <summary>隣のパネルへ動いている途中か（動いていれば、着くパネル。間で止まっているときも）。</summary>
    public IReadOnlyList<string> MovingTo { get; private set; } = [];

    /// <summary>キャリアの本当の高さ。</summary>
    public FieldCarrier Carrier { get; private set; } = FieldCarrier.Up;

    /// <summary>マップの外にあるか（切り離して、運び出した）。</summary>
    public bool CarriedAway { get; private set; }

    /// <summary>アラームで止まっている。</summary>
    public bool Alarm { get; private set; }

    /// <summary>再起動して、位置リセットを待っている。</summary>
    public bool Rebooted { get; private set; } = true;

    /// <summary>前回受け取ったコマンドの番号（忘れていれば -1）。</summary>
    public long LastReceived { get; private set; } = -1;

    /// <summary>まだ届いていない通知（送った順）。</summary>
    public List<AgvReport> Outgoing { get; } = [];

    /// <summary>
    /// システムの覚えと違うところにいるか（十字を見落として通り過ぎた、違うパネルに着いた）。人が見つけて位置リセットするまで、走ってはいけない。
    /// </summary>
    public bool Lost { get; private set; }

    /// <summary>まだ終えていない動作があるか。</summary>
    public bool HasWork => _steps.Count > 0;

    /// <summary>今、現物が使っているパネル（動いている途中なら、両側）。</summary>
    public IReadOnlyList<string> Occupied => CarriedAway ? [] : [Panel, .. MovingTo];

    /// <summary>現物が止まっていて、人が触れるか。</summary>
    public bool AtRest => Alarm || Rebooted || !HasWork;

    /// <summary>コマンドを受け取って、順に取り込む。</summary>
    public void Receive(IReadOnlyList<AgvOutgoingCommand> commands)
    {
        foreach (var command in commands)
        {
            // 動作コマンドは、2回渡すと同じ区間を2回走る（docs/domain/traffic.md「動作コマンドの受信の確認」）
            require(command is not AgvMotionCommand || command.Number > _largestReceived, $"{Id} に、受け取り済みの番号の動作コマンドが、また渡されました：{command}");
            _largestReceived = Math.Max(_largestReceived, command.Number);
            LastReceived = command.Number;
            switch (command)
            {
                case AgvMotionCommand motion:
                    Report(new AgvMotionReceivedReport(motion.Number));
                    foreach (var step in motion.Steps)
                    {
                        _steps.Enqueue(new FieldMove(motion.Number, step, _router));
                    }

                    break;
                case AgvLowerCarrierCommand lower:
                    _steps.Enqueue(new FieldLower(lower.Number, Measures: lower.Height is MeasureCarrierHeight));
                    break;
                case AgvRaiseCarrierCommand raise:
                    _steps.Enqueue(new FieldRaise(raise.Number));
                    break;
                case AgvEmergencyStopCommand:
                    Fail(AgvReportedError.ServerRequestedStop);
                    break;
                case AgvAlarmClearCommand clear:
                    Alarm = false;
                    Report(new AgvAlarmClearedReport(clear.Number));
                    break;
                case AgvPositionResetCommand reset:
                    // 切り離す前に頼まれた古い位置リセットが、先に届くことがある（続けて新しいものが届く）。本当の位置と合うかは、走るときに確かめる
                    ForgetSteps();
                    _believed = (reset.Panel.Value, reset.Heading.Degrees);
                    (Alarm, Rebooted) = (false, false);
                    Report(new AgvPositionResetCompletedReport(reset.Number));
                    break;
                default:
                    throw new InvalidOperationException($"知らないコマンドです：{command}");
            }
        }
    }

    /// <summary>現物を1つ進める：動き始めるか、動いていた動作を終えて知らせる。止まっていれば、何もしない。</summary>
    public void Progress()
    {
        if (Alarm || CarriedAway || !_steps.TryPeek(out var work) || _awaitingStop)
        {
            return;
        }

        if (work is not FieldMove next)
        {
            ProgressCarrier(work);
            return;
        }

        require(!Lost, $"{Id} は、見失ったまま、{next} を走り出しました。");
        require(_believed == (Panel, Heading), $"{Id} は {Panel}（{Heading}度）にいるのに、{_believed} にいると思ったまま、{next} を渡されました。");
        require(Carrier == FieldCarrier.Up, $"{Id} は、キャリアが上がっていない（{Carrier}）のに、{next} を渡されました。");
        var (to, heading, direction) = next.Step switch
        {
            AgvForwardStep s => (s.To.Value, Heading, AgvMoveDirection.Forward),
            AgvBackwardStep s => (s.To.Value, Heading, AgvMoveDirection.Backward),
            AgvRotateStep s => (Panel, s.Heading.Degrees, AgvMoveDirection.Forward),
            AgvFreeRotateStep s => (Panel, s.Heading.Degrees, AgvMoveDirection.Forward),
            AgvRotateSpecialStep s => (Panel, s.Heading.Degrees, AgvMoveDirection.Forward),
            _ => throw new InvalidOperationException($"知らない動作です：{next.Step}"),
        };
        if (MovingTo.Count == 0)
        {
            // 特殊消耗品受け渡しパネルでは、着いたら決まった角度へ回る。マニュアルでは、どの角度へも回れる。ラインに沿わない向きもゴールの向きとして許す
            // （今の向きと同じ角度へ回る指示は、マニュアルでだけ来る）
            var allowed = next.Router.MovesFrom(Panel, Heading, new Trip(Panel, Heading, Panel, [heading], new HashSet<string>()))
                .Any(m => m.To == to && m.Heading == heading && (m.Score.Backwards == 1) == (direction == AgvMoveDirection.Backward));
            allowed |= next.Step is AgvRotateStep or AgvFreeRotateStep or AgvRotateSpecialStep && heading == Heading && ManualAllowed;
            require(allowed, $"{Id} は、{Panel}（{Heading}度）から {next} ができません。");
            if (to != Panel)
            {
                MovingTo = [to];
                return; // 着くのは、次に進めたとき
            }
        }

        _steps.Dequeue();
        (var from, Panel, Heading, MovingTo) = (Panel, to, heading, []);
        _believed = (Panel, Heading);
        Report(from == to ? new AgvRotatedReport(next.Number, new(heading)) : new AgvMovedReport(next.Number, direction, new(to)));
    }

    /// <summary>エラーで止まる（残りの指示は持ったまま）。</summary>
    public void Fail(AgvReportedError kind)
    {
        Alarm = true;
        Report(new AgvErrorReport(kind));
    }

    /// <summary>マップを差し替えた。</summary>
    public void UseMap(ExhaustiveRouter changed) => _router = changed;

    /// <summary>着くはずの十字を見落として通り過ぎ、その先のパネルで止まって、エラーを知らせる（動いている途中のときだけ）。</summary>
    public void Overrun(string beyond)
    {
        (Panel, MovingTo, Lost) = (beyond, [], true);
        Fail(AgvReportedError.CrossMissed);
    }

    /// <summary>指示と違うパネルに着いて、着いたところをそのまま知らせる。システムが緊急停止を送ってくるまで待つ（動いている途中のときだけ）。</summary>
    public void ArriveAtWrongPanel(string wrong)
    {
        var move = (FieldMove)_steps.Peek();
        (Panel, MovingTo, Lost, _awaitingStop) = (wrong, [], true, true);
        Report(new AgvMovedReport(move.Number, move.Step is AgvBackwardStep ? AgvMoveDirection.Backward : AgvMoveDirection.Forward, new(wrong)));
    }

    /// <summary>再起動する：指示、番号、まだ届いていない通知を忘れ、通知の連番を 1 から数え直す。</summary>
    public void Reboot()
    {
        ForgetSteps();
        Outgoing.Clear();
        (LastReceived, _sequence, Alarm, Rebooted) = (-1, 0, false, true);
    }

    /// <summary>マニュアルで動かされているか（今の向きと同じ角度への回転も、指示されることがある）。</summary>
    public bool ManualAllowed { get; set; }

    /// <summary>人が、マップの外へ運び出す。</summary>
    public void CarryAway() => (CarriedAway, MovingTo, Lost) = (true, [], false);

    /// <summary>人が、マップの上のパネルへ戻す。</summary>
    public void PutBack(string panel, int heading) => (CarriedAway, Panel, Heading) = (false, panel, heading);

    /// <summary>人が、AGV を手で十字の上へ動かし、向きをそろえる（間で止まっていれば、両側のどちらかへ）。</summary>
    public void PushByHand(string to, int heading) => (Panel, Heading, MovingTo, Lost) = (to, heading, [], false);

    public override string ToString() =>
        $"{Id}：{(CarriedAway ? "マップの外" : Panel)}{string.Concat(MovingTo.Select(p => $"→{p}"))}（{Heading}度）、キャリア {Carrier}、残り {_steps.Count}、受信 {LastReceived}{(Alarm ? "、アラーム" : "")}{(Rebooted ? "、再起動" : "")}{(Lost ? "、見失っている" : "")}、届いていない通知 {Outgoing.Count}";

    private void ForgetSteps()
    {
        _steps.Clear();
        (_carrierStarted, _awaitingStop) = (false, false);
    }

    /// <summary>キャリアの上げ下げを進める：動かし始めるか、終えて知らせる。</summary>
    private void ProgressCarrier(FieldWork work)
    {
        if (!_carrierStarted)
        {
            (_carrierStarted, Carrier) = (true, FieldCarrier.Between);
            return;
        }

        _steps.Dequeue();
        _carrierStarted = false;
        switch (work)
        {
            case FieldLower lower:
                Carrier = FieldCarrier.Down;
                if (lower.Measures)
                {
                    Report(new AgvCarrierHeightMeasuredReport(lower.Number, 100));
                }

                Report(new AgvCarrierLoweredReport(lower.Number));
                break;
            case FieldRaise raise:
                Carrier = FieldCarrier.Up;
                Report(new AgvCarrierRaisedReport(raise.Number));
                break;
            default:
                throw new InvalidOperationException($"知らない仕事です：{work}");
        }
    }

    private void Report(AgvReport report) => Outgoing.Add(report with { Sequence = AgvReportSequence.Of(++_sequence) });
}

/// <summary>現物のキャリアの高さ。</summary>
internal enum FieldCarrier
{
    Up,

    /// <summary>上げ下げの途中。</summary>
    Between,

    Down,
}

/// <summary>現物の AGV が、受け取って持っている仕事。</summary>
internal abstract record FieldWork(long Number);

/// <summary>動作コマンドの中の、1つの動作。</summary>
/// <param name="Router">受け取ったときのマップでできる動き。</param>
internal sealed record FieldMove(long Number, AgvStep Step, ExhaustiveRouter Router) : FieldWork(Number);

/// <summary>キャリアを下げる。</summary>
internal sealed record FieldLower(long Number, bool Measures) : FieldWork(Number);

/// <summary>キャリアを上げる。</summary>
internal sealed record FieldRaise(long Number) : FieldWork(Number);
