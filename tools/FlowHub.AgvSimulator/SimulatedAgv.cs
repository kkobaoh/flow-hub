namespace FlowHub.AgvSimulator;

/// <summary>
/// 1台の AGV の動き。受け取ったコマンドを順に、時間をかけて行い、出す通知を返す（通信も待ちもしない。時刻は呼ぶ側が渡す）。
/// </summary>
/// <remarks>
/// - 動作コマンドは、受け取ったらすぐ受信を知らせ、動作ごとに、かかる時間のあとで完了を知らせる。次の動作は、前の動作を終えた時刻から始める。
/// - 緊急停止は、すぐに残りの動作を捨て、アラームにしてエラーを知らせる（完了の通知はない）。アラームの間は、動作とキャリアのコマンドを動かさない。
/// - 充電残量は、走った距離で減り、充電ピンのあるパネルに停車している間は増える。変わったときに知らせる。なくなったら、充電切れのエラーで止まる。
/// - 位置リセットを終えたら、今の充電残量も知らせる（登録されたばかりの AGV の残量を、システムが知るため）。
/// スレッドセーフではない（呼ぶ側が1つずつ呼ぶ）。
/// </remarks>
internal sealed class SimulatedAgv
{
    private readonly AgvSimulatorOptions _options;
    private readonly HashSet<string> _chargePanels;
    private readonly Queue<Work> _queue = new();
    private readonly List<string> _warnings = [];

    /// <summary>先頭の仕事を始めた時刻。</summary>
    private DateTimeOffset _startedAt;

    /// <summary>停車して充電を数え始めた時刻（動いている間は null）。</summary>
    private DateTimeOffset? _idleSince;

    private int _drainedMm;

    public SimulatedAgv(AgvSimulatorOptions options, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        _options = options;
        _chargePanels = [.. options.ChargePanels];
        Battery = options.InitialBatteryPercent;
        _idleSince = now;
    }

    /// <summary>今いるパネル（位置リセットするまでは null）。</summary>
    public string? Panel { get; private set; }

    /// <summary>今の向き（位置リセットするまでは null）。</summary>
    public int? Heading { get; private set; }

    /// <summary>充電残量（%）。</summary>
    public int Battery { get; private set; }

    /// <summary>アラーム中か（緊急停止か、充電切れのあと。アラームクリアで戻る）。</summary>
    public bool Alarm { get; private set; }

    /// <summary>次に知らせることがある時刻（なければ null）。</summary>
    public DateTimeOffset? NextDue =>
        _queue.TryPeek(out var head) ? _startedAt + head.Duration
        : _idleSince is { } since && IsCharging ? since + ChargeInterval
        : null;

    private TimeSpan ChargeInterval => TimeSpan.FromSeconds(_options.ChargeSecondsPerPercent);

    private bool IsCharging => Panel is not null && _chargePanels.Contains(Panel) && Battery < 100;

    /// <summary>今、充電しているか（充電ピンのあるパネルに停車していて、満充電でない）。</summary>
    private bool ChargingNow => _queue.Count == 0 && _idleSince is not null && IsCharging;

    /// <summary>最後に知らせた、充電しているか。</summary>
    private bool _reportedCharging;

    /// <summary>今の充電残量と、充電しているかの通知（知らせた値として覚える）。</summary>
    public AgvNotification BatteryNotification()
    {
        _reportedCharging = ChargingNow;
        return AgvNotification.Battery(Battery, _reportedCharging);
    }

    /// <summary>充電しているかが、最後に知らせたものから変わっていたら知らせる。</summary>
    private void ReportChargingChange(List<AgvNotification> output)
    {
        if (ChargingNow != _reportedCharging)
        {
            output.Add(BatteryNotification());
        }
    }

    /// <summary>コマンドを受け取る。すぐに出す通知（受信の完了、緊急停止のエラー、待たずに終わるコマンドの完了）を返す。</summary>
    public IReadOnlyList<AgvNotification> Receive(IEnumerable<AgvCommand> commands, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var output = new List<AgvNotification>();
        foreach (var command in commands)
        {
            AdvanceCore(now, output); // 先に受けた、待たずに終わるコマンドを先に終える（通知の順を、受けた順にそろえる）
            switch (command)
            {
                case EmergencyStopCommand:
                    _queue.Clear(); // 今の動作も、ここで止める（終えていない動作の完了は知らせない）
                    Alarm = true;
                    output.Add(AgvNotification.Error(AgvErrorKind.ServerRequestedStop));
                    break;
                case MotionCommand motion when Alarm:
                    _warnings.Add($"アラームの間に動作コマンド {motion.Number} を受け取ったので、動かしません。");
                    break;
                case MotionCommand motion:
                    output.Add(AgvNotification.MotionReceived(motion.Number));
                    foreach (var step in motion.Steps)
                    {
                        Enqueue(StepWork(motion.Number, step), now);
                    }

                    break;
                case LowerCarrierCommand or RaiseCarrierCommand when Alarm:
                    _warnings.Add($"アラームの間にキャリアのコマンド {command.Number} を受け取ったので、動かしません。");
                    break;
                case LowerCarrierCommand lower:
                    Enqueue(new Work(Seconds(_options.CarrierSeconds), Complete: () =>
                        lower.HeightMm is null
                            ? [AgvNotification.CarrierHeightMeasured(lower.Number, _options.MeasuredHeightMm), AgvNotification.CarrierLowered(lower.Number)]
                            : [AgvNotification.CarrierLowered(lower.Number)]), now);
                    break;
                case RaiseCarrierCommand raise:
                    Enqueue(new Work(Seconds(_options.CarrierSeconds), Complete: () => [AgvNotification.CarrierRaised(raise.Number)]), now);
                    break;
                case AlarmClearCommand clear:
                    Enqueue(new Work(TimeSpan.Zero, Complete: () =>
                    {
                        Alarm = false;
                        return [AgvNotification.AlarmCleared(clear.Number)];
                    }), now);
                    break;
                case PositionResetCommand reset:
                    Enqueue(new Work(TimeSpan.Zero, Complete: () =>
                    {
                        (Panel, Heading) = (reset.Panel, reset.Heading);
                        return [AgvNotification.PositionResetCompleted(reset.Number), BatteryNotification()];
                    }), now);
                    break;
                default:
                    throw new ArgumentException($"知らないコマンドです（{command.GetType().Name}）。", nameof(commands));
            }
        }

        AdvanceCore(now, output); // 待たずに終わるコマンドは、ここで終える
        ReportChargingChange(output);
        return output;
    }

    /// <summary>
    /// 再起動したときに、システムが把握していた位置から始める（GET position の応答）。位置リセットとちがい、通知は出さない。
    /// </summary>
    public void RestorePosition(AgvPosition position)
    {
        ArgumentNullException.ThrowIfNull(position);
        (Panel, Heading) = (position.Panel, position.Heading);
    }

    /// <summary>時刻を進め、その時刻までに終えた動作の完了と、充電残量の変化を、起きた順に返す。</summary>
    public IReadOnlyList<AgvNotification> Advance(DateTimeOffset now)
    {
        var output = new List<AgvNotification>();
        AdvanceCore(now, output);
        ReportChargingChange(output);
        return output;
    }

    /// <summary>たまった警告（動かさなかったコマンドなど）を取り出す。</summary>
    public IReadOnlyList<string> TakeWarnings()
    {
        var warnings = _warnings.ToArray();
        _warnings.Clear();
        return warnings;
    }

    private void AdvanceCore(DateTimeOffset now, List<AgvNotification> output)
    {
        while (_queue.TryPeek(out var head) && _startedAt + head.Duration <= now)
        {
            _queue.Dequeue();
            var finishedAt = _startedAt + head.Duration;
            output.AddRange(head.Complete());
            _startedAt = finishedAt;
            if (_queue.Count == 0)
            {
                _idleSince = finishedAt;
            }
        }

        Charge(now, output);
    }

    private void Charge(DateTimeOffset now, List<AgvNotification> output)
    {
        if (_queue.Count > 0 || _idleSince is not { } since)
        {
            return;
        }

        if (!IsCharging)
        {
            _idleSince = now; // 充電できない間は数えない
            return;
        }

        var gained = (int)((now - since) / ChargeInterval);
        if (gained <= 0)
        {
            return;
        }

        Battery = Math.Min(100, Battery + gained);
        _idleSince = since + (gained * ChargeInterval);
        output.Add(BatteryNotification());
    }

    private void Enqueue(Work work, DateTimeOffset now)
    {
        if (_queue.Count == 0)
        {
            _startedAt = now;
            _idleSince = null; // 動き始めたので、充電は止まる
        }

        _queue.Enqueue(work);
    }

    private Work StepWork(long number, MotionStep step) => step switch
    {
        MoveStep move => new Work(Seconds(move.DistanceMm / _options.SpeedMmPerSecond), Complete: () => Moved(number, move)),
        RotateStep rotate => new Work(Seconds(RotationDegrees(rotate.Heading) / 90.0 * _options.RotateSecondsPer90Degrees), Complete: () =>
        {
            Heading = rotate.Heading;
            return [AgvNotification.Rotated(number, rotate.Heading)];
        }),
        _ => throw new ArgumentException($"知らない動作です（{step.GetType().Name}）。", nameof(step)),
    };

    private List<AgvNotification> Moved(long number, MoveStep move)
    {
        Panel = move.Panel;
        var output = new List<AgvNotification> { AgvNotification.Moved(number, move.Direction, move.Panel) };
        _drainedMm += move.DistanceMm;
        var used = _drainedMm / _options.DrainMmPerPercent;
        if (used > 0 && Battery > 0)
        {
            _drainedMm -= used * _options.DrainMmPerPercent;
            Battery = Math.Max(0, Battery - used);
            output.Add(BatteryNotification());
            if (Battery == 0)
            {
                _queue.Clear(); // 残りの動作は捨てる（この動作は、終えたときに先頭から外してある）
                Alarm = true;
                output.Add(AgvNotification.Error(AgvErrorKind.BatteryDepleted));
            }
        }

        return output;
    }

    /// <summary>今の向きから、近いほうに回ったときの角度（向きがわからなければ 90度とみなす）。</summary>
    private int RotationDegrees(int target)
    {
        if (Heading is not { } current)
        {
            return 90;
        }

        var difference = Math.Abs(target - current) % 360;
        return Math.Min(difference, 360 - difference);
    }

    private static TimeSpan Seconds(double seconds) => TimeSpan.FromSeconds(seconds);

    /// <summary>かかる時間と、終えたときにすること（状態を変えて、出す通知を返す）。</summary>
    private sealed record Work(TimeSpan Duration, Func<IReadOnlyList<AgvNotification>> Complete);
}
