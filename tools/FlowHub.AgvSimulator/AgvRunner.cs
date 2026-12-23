using System.Text.Json;
using System.Threading.Channels;

namespace FlowHub.AgvSimulator;

/// <summary>
/// 1台の AGV を動かす。コマンドを取りに行く、時刻を進めて動作を終える、通知を送る、の3つを並べて行う。
/// </summary>
/// <remarks>
/// - 起動したら、システムが把握していた位置を聞き（わかれば、そこから始める）、今の充電残量を知らせる。コマンドの番号は -1 から取りに行く（再起動と同じ）。
/// - 通知は、出した順に1つずつ送る。つながらない・時間切れなら、待って同じ通知を送り直す（順番を崩さない）。断られた通知は、ログに残して飛ばす。
/// - 応答の JSON が壊れているなど、やり直せない失敗をしたら、わけをログに出して、この AGV だけ止める（ほかの AGV は動き続ける。2026-12-23）。
/// - AGV の状態（<see cref="SimulatedAgv"/>）は、ロックの中でだけ触り、ロックの中では通信しない。
/// </remarks>
internal sealed class AgvRunner(string agvSerialNumber, IAgvServer server, AgvSimulatorOptions options, TimeProvider clock, Action<string> log)
{
    /// <summary>つながらないときに、送り直すまで待つ時間。</summary>
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);

    private readonly Lock _gate = new();
    private readonly Channel<AgvNotification> _outbox = Channel.CreateUnbounded<AgvNotification>(new UnboundedChannelOptions { SingleReader = true });
    private SimulatedAgv? _agv;
    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>止める合図まで動かす。合図で止めたら <see cref="OperationCanceledException"/>、失敗して止めたら、ログに出してふつうに終わる。</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await DriveAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException e) when (!cancellationToken.IsCancellationRequested)
        {
            log($"{agvSerialNumber}：システムの応答を読めないので、この AGV を止めます（{e.Message}）。");
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            log($"{agvSerialNumber}：思わぬ失敗をしたので、この AGV を止めます（{e}）。");
        }
    }

    private async Task DriveAsync(CancellationToken cancellationToken)
    {
        var position = await RetryAsync(server.GetPositionAsync, cancellationToken).ConfigureAwait(false);
        var agv = new SimulatedAgv(options, clock.GetUtcNow());
        if (position is not null)
        {
            agv.RestorePosition(position);
            log($"{agvSerialNumber}：システムが把握していた位置 {position.Panel}（{position.Heading}度）から始めます。");
        }
        else
        {
            log($"{agvSerialNumber}：位置がわからないので、画面で位置リセットするのを待ちます。");
        }

        lock (_gate)
        {
            _agv = agv;
        }

        Publish([agv.BatteryNotification()]);

        // どれか1つが失敗したら、残りも止めてから、その失敗を伝える（半分だけ動き続けないように）
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task[] works = [PollAsync(stop.Token), TickAsync(stop.Token), SendAsync(stop.Token)];
        var first = await Task.WhenAny(works).ConfigureAwait(false);
        await stop.CancelAsync().ConfigureAwait(false);
        await Task.WhenAll(works).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await first.ConfigureAwait(false);
    }

    /// <summary>コマンドを取りに行き、AGV に渡す。</summary>
    private async Task PollAsync(CancellationToken cancellationToken)
    {
        var lastReceived = -1L;
        while (true)
        {
            var batch = await RetryAsync(token => server.GetCommandsAsync(lastReceived, token), cancellationToken).ConfigureAwait(false);
            foreach (var warning in batch.Warnings)
            {
                log($"{agvSerialNumber}：{warning}");
            }

            lastReceived = batch.LastNumber ?? lastReceived;
            foreach (var command in batch.Commands)
            {
                log($"{agvSerialNumber}：コマンド {command.Number} を受け取りました（{Describe(command)}）。");
            }

            IReadOnlyList<AgvNotification> notifications;
            IReadOnlyList<string> warnings;
            lock (_gate)
            {
                notifications = _agv!.Receive(batch.Commands, clock.GetUtcNow());
                warnings = _agv.TakeWarnings();
                _wake.TrySetResult(); // 次に終える時刻が変わったので、時刻を進める側を起こす
            }

            foreach (var warning in warnings)
            {
                log($"{agvSerialNumber}：{warning}");
            }

            Publish(notifications);
        }
    }

    /// <summary>次に知らせることがある時刻まで待ち、時刻を進める。コマンドを受けたら、待ち直す。</summary>
    private async Task TickAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task wake;
            DateTimeOffset? due;
            IReadOnlyList<AgvNotification> notifications;
            var now = clock.GetUtcNow();
            lock (_gate)
            {
                if (_wake.Task.IsCompleted)
                {
                    _wake = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                }

                wake = _wake.Task;
                notifications = _agv!.Advance(now);
                due = _agv.NextDue;
            }

            Publish(notifications);
            // 起こされるか、次の期限まで待つ（時間切れは例外にしない。取り消されたら例外）
            var delay = due is { } at ? Max(at - now, TimeSpan.Zero) : Timeout.InfiniteTimeSpan;
            await wake.WaitAsync(delay, clock, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>通知を、出した順に1つずつ、1 から1つずつ増える連番を添えて送る（送り直すときは、同じ連番）。</summary>
    private async Task SendAsync(CancellationToken cancellationToken)
    {
        var sequence = 0L;
        await foreach (var notification in _outbox.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            var numbered = ++sequence;
            var result = await RetryAsync(token => server.NotifyAsync(notification, numbered, token), cancellationToken).ConfigureAwait(false);
            switch (result)
            {
                case NotifyResult.Accepted:
                    log($"{agvSerialNumber}：通知しました {AgvWire.Write(notification)}");
                    break;
                case NotifyResult.Rejected:
                    log($"{agvSerialNumber}：通知 {AgvWire.Write(notification)} を断られました（読めないか、登録されていない）。送り直しません。");
                    break;
                default:
                    throw new InvalidOperationException($"知らない結果です（{result}）。");
            }
        }
    }

    private void Publish(IReadOnlyList<AgvNotification> notifications)
    {
        foreach (var notification in notifications)
        {
            _outbox.Writer.TryWrite(notification); // 上限のない入れ物なので、いつも入る
        }
    }

    /// <summary>つながらない・時間切れなら、ログに残して、待ってからやり直す。</summary>
    private async Task<T> RetryAsync<T>(Func<CancellationToken, Task<T>> call, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return await call(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (e is HttpRequestException or TimeoutException && !cancellationToken.IsCancellationRequested)
            {
                log($"{agvSerialNumber}：システムとやり取りできませんでした（{e.Message}）。{RetryDelay.TotalSeconds:F0}秒後にやり直します。");
            }

            await Task.Delay(RetryDelay, clock, cancellationToken).ConfigureAwait(false);
        }
    }

    private static TimeSpan Max(TimeSpan a, TimeSpan b) => a > b ? a : b;

    /// <summary>ログに出す、コマンドの中身（通信の仕様の名前で）。</summary>
    private static string Describe(AgvCommand command) => command switch
    {
        MotionCommand motion => $"motion：{string.Join("、", motion.Steps.Select(step => step switch
        {
            MoveStep move => $"{move.Direction.ToString().ToLowerInvariant()} {move.Panel}",
            RotateStep rotate => $"rotate {rotate.Heading}",
            _ => throw new InvalidOperationException($"知らない動作です（{step.GetType().Name}）。"),
        }))}",
        EmergencyStopCommand => "emergencyStop",
        AlarmClearCommand => "alarmClear",
        PositionResetCommand reset => $"positionReset {reset.Panel} {reset.Heading}",
        LowerCarrierCommand lower => lower.HeightMm is { } height ? $"lowerCarrier {height}mm" : "lowerCarrier（高さを測る）",
        RaiseCarrierCommand => "raiseCarrier",
        _ => throw new InvalidOperationException($"知らないコマンドです（{command.GetType().Name}）。"),
    };
}
