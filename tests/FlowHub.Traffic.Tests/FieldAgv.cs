using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 現場にある、現物の AGV。システムの中の覚えとは別に、本当にいる場所と、受け取った残りの指示を持つ（docs/agv-protocol.md のとおりに動く）。
/// </summary>
/// <remarks>
/// 緊急停止やエラーで止まったら、残りの指示を持ったまま待ち、アラームクリアで続きを再開する。位置リセットで、指示を捨てる。
/// 再起動すると、指示と番号を忘れる（パネルの間で止まることもある）。
/// </remarks>
internal sealed class FieldAgv(AgvSerialNumber id, string panel, int heading, ExhaustiveRouter router, Action<bool, string> require)
{
    private readonly Queue<(long Number, AgvStep Step)> _steps = [];
    private long _sequence;

    /// <summary>前回までに受け取ったコマンドの、一番大きい番号（再起動しても残す。同じ指示を2回受け取っていないかを確かめるため）。</summary>
    private long _largestReceived = -1;

    public AgvSerialNumber Id { get; } = id;

    public string Panel { get; private set; } = panel;

    public int Heading { get; private set; } = heading;

    /// <summary>隣のパネルへ動いている途中か（動いていれば、着くパネル。間で止まっているときも）。</summary>
    public IReadOnlyList<string> MovingTo { get; private set; } = [];

    /// <summary>アラームで止まっている。</summary>
    public bool Alarm { get; private set; }

    /// <summary>再起動して、位置リセットを待っている。</summary>
    public bool Rebooted { get; private set; } = true;

    /// <summary>前回受け取ったコマンドの番号（忘れていれば -1）。</summary>
    public long LastReceived { get; private set; } = -1;

    /// <summary>まだ届いていない通知（送った順）。</summary>
    public List<AgvReport> Outgoing { get; } = [];

    /// <summary>まだ終えていない動作があるか。</summary>
    public bool HasWork => _steps.Count > 0;

    /// <summary>今、現物が使っているパネル（動いている途中なら、両側）。</summary>
    public IReadOnlyList<string> Occupied => [Panel, .. MovingTo];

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
                        _steps.Enqueue((motion.Number, step));
                    }

                    break;
                case AgvEmergencyStopCommand:
                    Fail(AgvReportedError.ServerRequestedStop);
                    break;
                case AgvAlarmClearCommand clear:
                    Alarm = false;
                    Report(new AgvAlarmClearedReport(clear.Number));
                    break;
                case AgvPositionResetCommand reset:
                    require(Occupied.SequenceEqual([reset.Panel.Value]), $"{Id} は {string.Join("と", Occupied)} にいるのに、{reset.Panel} への位置リセットが届きました。");
                    _steps.Clear();
                    (Heading, Alarm, Rebooted) = (reset.Heading.Degrees, false, false);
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
        if (Alarm || !_steps.TryPeek(out var next))
        {
            return;
        }

        var (to, heading, direction) = next.Step switch
        {
            AgvForwardStep s => (s.To.Value, Heading, AgvMoveDirection.Forward),
            AgvBackwardStep s => (s.To.Value, Heading, AgvMoveDirection.Backward),
            AgvRotateStep s => (Panel, s.Heading.Degrees, AgvMoveDirection.Forward),
            AgvRotateSpecialStep s => (Panel, s.Heading.Degrees, AgvMoveDirection.Forward),
            _ => throw new InvalidOperationException($"知らない動作です：{next.Step}"),
        };
        if (MovingTo.Count == 0)
        {
            // 特殊消耗品受け渡しパネルでは、着いたら決まった角度へ回るので、ラインに沿わない向きもゴールの向きとして許す
            var allowed = router.MovesFrom(Panel, Heading, new Trip(Panel, Heading, Panel, [heading], new HashSet<string>()))
                .Any(m => m.To == to && m.Heading == heading && (m.Score.Backwards == 1) == (direction == AgvMoveDirection.Backward));
            require(allowed, $"{Id} は、{Panel}（{Heading}度）から {next} ができません。");
            if (to != Panel)
            {
                MovingTo = [to];
                return; // 着くのは、次に進めたとき
            }
        }

        _steps.Dequeue();
        (var from, Panel, Heading, MovingTo) = (Panel, to, heading, []);
        Report(from == to ? new AgvRotatedReport(next.Number, new(heading)) : new AgvMovedReport(next.Number, direction, new(to)));
    }

    /// <summary>エラーで止まる（残りの指示は持ったまま）。</summary>
    public void Fail(AgvReportedError kind)
    {
        Alarm = true;
        Report(new AgvErrorReport(kind));
    }

    /// <summary>再起動する：指示、番号、まだ届いていない通知を忘れ、通知の連番を 1 から数え直す。</summary>
    public void Reboot()
    {
        _steps.Clear();
        Outgoing.Clear();
        (LastReceived, _sequence, Alarm, Rebooted) = (-1, 0, false, true);
    }

    /// <summary>人が、間で止まった AGV を、両側のどちらかの十字の上まで手で動かす。</summary>
    public void PushByHand(string to) => (Panel, MovingTo) = (to, []);

    public override string ToString() =>
        $"{Id}：{Panel}{string.Concat(MovingTo.Select(p => $"→{p}"))}（{Heading}度）、残り {_steps.Count}、受信 {LastReceived}{(Alarm ? "、アラーム" : "")}{(Rebooted ? "、再起動" : "")}、届いていない通知 {Outgoing.Count}";

    private void Report(AgvReport report) => Outgoing.Add(report with { Sequence = AgvReportSequence.Of(++_sequence) });
}
