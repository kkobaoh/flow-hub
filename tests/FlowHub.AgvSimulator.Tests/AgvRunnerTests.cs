using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.AgvSimulator.Tests;

public sealed class AgvRunnerTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 6, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task 起動したら充電残量を知らせコマンドを取りに行って動き完了を順に知らせる()
    {
        var (server, clock, run, cancel) = StartRunner(position: null);
        try
        {
            await server.WaitForAsync(1, clock);
            Assert.Equal([AgvNotification.Battery(100, Charging: false)], server.Notified);

            server.Push(new CommandBatch([new PositionResetCommand(1, "A", 0), new MotionCommand(2, [new MoveStep(MoveDirection.Forward, 500, "B")])], 2, []));
            await server.WaitForAsync(5, clock);

            Assert.Equal(
                [AgvNotification.Battery(100, Charging: false), AgvNotification.PositionResetCompleted(1), AgvNotification.Battery(100, Charging: false), AgvNotification.MotionReceived(2), AgvNotification.Moved(2, MoveDirection.Forward, "B")],
                server.Notified);
            Assert.Equal([-1L, 2L], server.Polled.Take(2));
        }
        finally
        {
            await StopAsync(run, cancel);
        }
    }

    [Fact]
    public async Task 受け取ったコマンドと送った通知をログに残す()
    {
        var logs = new RecordingLog();
        var (server, clock, run, cancel) = StartRunner(position: null, log: logs.Write);
        try
        {
            server.Push(new CommandBatch([new PositionResetCommand(7, "A", 90)], 7, []));
            await server.WaitForAsync(3, clock);
            await logs.WaitForAsync(l => l.Contains("positionResetCompleted", StringComparison.Ordinal)); // 送ったあとにログを書くので、書かれるのを待つ

            Assert.Contains(logs.Lines, l => l.Contains("AG0001", StringComparison.Ordinal) && l.Contains("コマンド 7", StringComparison.Ordinal) && l.Contains("positionReset", StringComparison.Ordinal));
            Assert.Contains(logs.Lines, l => l.Contains("AG0001", StringComparison.Ordinal) && l.Contains("""{"type":"positionResetCompleted","number":7}""", StringComparison.Ordinal));
        }
        finally
        {
            await StopAsync(run, cancel);
        }
    }

    [Fact]
    public async Task 再起動したらシステムが把握していた位置から動く()
    {
        var (server, clock, run, cancel) = StartRunner(position: new AgvPosition("A", 0));
        try
        {
            await server.WaitForAsync(1, clock);
            server.Push(new CommandBatch([new MotionCommand(1, [new RotateStep(180)])], 1, []));

            // 0度から180度は 4秒。位置がわからなければ 90度ぶん（2秒）になるので、時間で見分ける
            await server.WaitForAsync(3, clock);
            Assert.True(clock.GetUtcNow() >= Start.AddSeconds(4), $"回転を {clock.GetUtcNow() - Start} で終えた");
            Assert.Equal(AgvNotification.Rotated(1, 180), server.Notified[^1]);
        }
        finally
        {
            await StopAsync(run, cancel);
        }
    }

    [Fact]
    public async Task 送れなかった通知は待って送り直し順番を保つ()
    {
        var (server, clock, run, cancel) = StartRunner(position: null, failFirstNotifications: 1);
        try
        {
            server.Push(new CommandBatch([new PositionResetCommand(1, "A", 0)], 1, []));
            await server.WaitForAsync(3, clock);

            Assert.Equal([AgvNotification.Battery(100, Charging: false), AgvNotification.PositionResetCompleted(1), AgvNotification.Battery(100, Charging: false)], server.Notified);
        }
        finally
        {
            await StopAsync(run, cancel);
        }
    }

    // ---- 分岐 ----

    [Fact]
    public async Task 断られた通知はログに残して送り直さず次の通知へ進む()
    {
        var logs = new RecordingLog();
        var (server, clock, run, cancel) = StartRunner(position: null, rejectFirstNotifications: 1, log: logs.Write);
        try
        {
            server.Push(new CommandBatch([new PositionResetCommand(1, "A", 0)], 1, []));
            await server.WaitForAsync(2, clock);

            // 起動のときの充電残量は断られた。送ったのは1回だけで、あとの通知は順に届く
            Assert.Equal([AgvNotification.PositionResetCompleted(1), AgvNotification.Battery(100, Charging: false)], server.Notified);
            Assert.Equal(
                [AgvNotification.Battery(100, Charging: false), AgvNotification.PositionResetCompleted(1), AgvNotification.Battery(100, Charging: false)],
                server.Attempted);
            Assert.Contains(logs.Lines, l => l.Contains("AG0001", StringComparison.Ordinal) && l.Contains("""{"type":"battery""", StringComparison.Ordinal) && l.Contains("断られました", StringComparison.Ordinal));
            Assert.Equal(clock.Start, clock.GetUtcNow()); // 待ってやり直すこともしない
        }
        finally
        {
            await StopAsync(run, cancel);
        }
    }

    [Fact]
    public async Task コマンドを取りに行けなかったら待って同じ番号から取りに行き直す()
    {
        var logs = new RecordingLog();
        var (server, clock, run, cancel) = StartRunner(position: null, failFirstPolls: 2, log: logs.Write);
        try
        {
            server.Push(new CommandBatch([new PositionResetCommand(1, "A", 0)], 1, []));
            await server.WaitForAsync(3, clock);
            await server.WaitForPollsAsync(4, clock);

            Assert.Equal([-1L, -1L, -1L, 1L], server.Polled); // 2回失敗し、3回目で受け取り、次は受け取った番号から
            Assert.Equal(AgvNotification.PositionResetCompleted(1), server.Notified[1]);
            Assert.Equal(2, logs.Lines.Count(l => l.Contains("システムとやり取りできませんでした", StringComparison.Ordinal)));
            Assert.Equal(clock.Start.AddSeconds(2), clock.GetUtcNow()); // 1秒ずつ待って、やり直した
        }
        finally
        {
            await StopAsync(run, cancel);
        }
    }

    [Fact]
    public async Task 読めなかったコマンドの警告をログに出しその番号までは受け取ったことにする()
    {
        var logs = new RecordingLog();
        var (server, clock, run, cancel) = StartRunner(position: null, log: logs.Write);
        try
        {
            await server.WaitForAsync(1, clock);
            server.Push(new CommandBatch([], 5, ["コマンド 5 を読めませんでした（知らない種類）。"]));
            await server.WaitForPollsAsync(2, clock);
            await logs.WaitForAsync(l => l.Contains("コマンド 5 を読めませんでした", StringComparison.Ordinal));

            Assert.Contains("AG0001：コマンド 5 を読めませんでした（知らない種類）。", logs.Lines);
            Assert.Equal([-1L, 5L], server.Polled);
            Assert.Equal([AgvNotification.Battery(100, Charging: false)], server.Notified); // 読めなかったコマンドでは、動かない
        }
        finally
        {
            await StopAsync(run, cancel);
        }
    }

    [Fact]
    public async Task アラームの間に受け取ってすぐには動かさないコマンドの警告をログに出す()
    {
        var logs = new RecordingLog();
        var (server, clock, run, cancel) = StartRunner(position: new AgvPosition("A", 0), log: logs.Write);
        try
        {
            server.Push(new CommandBatch([new EmergencyStopCommand(1), new MotionCommand(2, [new RotateStep(180)])], 2, []));
            await server.WaitForPollsAsync(2, clock);
            await logs.WaitForAsync(l => l.Contains("アラームクリアのあとに動かします", StringComparison.Ordinal));

            Assert.Contains(logs.Lines, l => l.StartsWith("AG0001：", StringComparison.Ordinal) && l.Contains("コマンド 2", StringComparison.Ordinal) && l.Contains("アラームクリアのあとに動かします", StringComparison.Ordinal));
        }
        finally
        {
            await StopAsync(run, cancel);
        }
    }

    [Fact]
    public async Task 通知に1から1つずつ増える連番を添え送り直すときは同じ連番で送る()
    {
        var (server, clock, run, cancel) = StartRunner(position: null, failFirstNotifications: 1);
        try
        {
            await server.WaitForAsync(1, clock);
            server.Push(new CommandBatch([new PositionResetCommand(1, "A", 0)], 1, []));
            await server.WaitForAsync(3, clock);

            // 1件めは、つながらずに送り直した（同じ連番 1 で）
            Assert.Equal([1L, 2L, 3L], server.Sequences);
        }
        finally
        {
            await StopAsync(run, cancel);
        }
    }

    [Fact]
    public async Task 応答のJSONが壊れていたらわけをログに出してそのAGVだけ止まる()
    {
        var logs = new RecordingLog();
        var (server, clock, run, cancel) = StartRunner(position: null, log: logs.Write);
        await server.WaitForAsync(1, clock);

        server.PushBroken();
        await run.WaitAsync(SignalTimeout, TestContext.Current.CancellationToken); // 例外にせずに終わる（ほかの AGV は動き続ける）

        Assert.Contains(logs.Lines, l => l.StartsWith("AG0001：", StringComparison.Ordinal) && l.Contains("壊れた応答", StringComparison.Ordinal) && l.Contains("止めます", StringComparison.Ordinal));
        Assert.Equal([-1L], server.Polled); // やり直さない
        Assert.False(cancel.IsCancellationRequested);
        cancel.Dispose();
    }

    // ---- 準備と偽物 ----

    /// <summary>合図を待つ上限（実時間）。ふつうは合図ですぐ進む。来ないときに、テストを止めずに失敗させるためだけに使う。</summary>
    private static readonly TimeSpan SignalTimeout = TimeSpan.FromSeconds(30);

    private static (FakeServer Server, SignalingClock Clock, Task Run, CancellationTokenSource Cancel) StartRunner(
        AgvPosition? position, int failFirstNotifications = 0, int rejectFirstNotifications = 0, int failFirstPolls = 0, Action<string>? log = null)
    {
        var clock = new SignalingClock(Start);
        var server = new FakeServer(position, failFirstNotifications, rejectFirstNotifications, failFirstPolls);
        var options = new AgvSimulatorOptions();
        var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var runner = new AgvRunner("AG0001", server, options, clock, log ?? (_ => { }));
        return (server, clock, Task.Run(() => runner.RunAsync(cancel.Token), cancel.Token), cancel);
    }

    private static async Task StopAsync(Task run, CancellationTokenSource cancel)
    {
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        cancel.Dispose();
    }

    /// <summary>
    /// 公式の仮の時計に、「タイマーが作られた」合図を足したもの。AGV が時刻を待ち始めたら（動作の終わり、やり直しの待ち）、
    /// テストがその待ち時間だけ時刻を進める（実時間では待たない）。
    /// </summary>
    private sealed class SignalingClock(DateTimeOffset start) : FakeTimeProvider(start)
    {
        private readonly Channel<TimeSpan> _waits = Channel.CreateUnbounded<TimeSpan>();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            if (dueTime != Timeout.InfiniteTimeSpan)
            {
                _waits.Writer.TryWrite(dueTime); // 上限のない入れ物なので、いつも入る
            }

            return timer;
        }

        /// <summary>
        /// <paramref name="reached"/> が終わるまで、作られたタイマーの待ち時間ぶんずつ時刻を進める。
        /// 合図（タイマーが作られた、<paramref name="reached"/> が終わった）だけで進み、実時間の待ちには頼らない。
        /// </summary>
        public async Task<bool> AdvanceUntilAsync(Task reached)
        {
            var token = TestContext.Current.CancellationToken;
            using var giveUp = CancellationTokenSource.CreateLinkedTokenSource(token);
            giveUp.CancelAfter(SignalTimeout);
            while (!reached.IsCompleted)
            {
                var created = _waits.Reader.WaitToReadAsync(giveUp.Token).AsTask();
                await Task.WhenAny(reached, created);
                if (giveUp.IsCancellationRequested)
                {
                    token.ThrowIfCancellationRequested();
                    return false; // 合図が来なかった
                }

                while (!reached.IsCompleted && _waits.Reader.TryRead(out var wait))
                {
                    Advance(wait);
                }
            }

            return true;
        }
    }

    /// <summary>ログを覚え、待っている文が書かれたら合図する。</summary>
    private sealed class RecordingLog
    {
        private readonly List<string> _lines = [];
        private readonly List<(Func<string, bool> Matches, TaskCompletionSource Written)> _waiters = [];

        public IReadOnlyList<string> Lines
        {
            get
            {
                lock (_lines)
                {
                    return [.. _lines];
                }
            }
        }

        public void Write(string message)
        {
            lock (_lines)
            {
                _lines.Add(message);
                foreach (var (_, written) in _waiters.Where(w => w.Matches(message)))
                {
                    written.TrySetResult();
                }
            }
        }

        /// <summary>当てはまる文がログに書かれるまで待つ（もう書かれていれば、すぐ戻る）。</summary>
        public async Task WaitForAsync(Func<string, bool> matches)
        {
            var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_lines)
            {
                if (_lines.Any(matches))
                {
                    return;
                }

                _waiters.Add((matches, written));
            }

            try
            {
                await written.Task.WaitAsync(SignalTimeout, TestContext.Current.CancellationToken);
            }
            catch (TimeoutException)
            {
                Assert.Fail($"待っている文がログに書かれませんでした：{string.Join(" / ", Lines)}");
            }
        }
    }

    /// <summary>
    /// 偽のサーバー。受けた通知と、取りに来た番号を覚え、決めた件数になったら合図する。
    /// はじめの何回かを、つながらない・断る、にできる。
    /// </summary>
    private sealed class FakeServer(AgvPosition? position, int failFirstNotifications, int rejectFirstNotifications, int failFirstPolls) : IAgvServer
    {
        private readonly Channel<CommandBatch?> _batches = Channel.CreateUnbounded<CommandBatch?>();
        private readonly Lock _lock = new();
        private readonly List<AgvNotification> _attempted = [];
        private readonly List<AgvNotification> _notified = [];
        private readonly List<long> _sequences = [];
        private readonly List<long> _polled = [];
        private readonly List<(Func<bool> Reached, TaskCompletionSource Signal)> _waiters = [];
        private int _notifyFailures = failFirstNotifications;
        private int _rejections = rejectFirstNotifications;
        private int _pollFailures = failFirstPolls;

        /// <summary>受け付けた通知（届いた順）。</summary>
        public IReadOnlyList<AgvNotification> Notified
        {
            get
            {
                lock (_lock)
                {
                    return [.. _notified];
                }
            }
        }

        /// <summary>受け付けた通知の連番（届いた順）。</summary>
        public IReadOnlyList<long> Sequences
        {
            get
            {
                lock (_lock)
                {
                    return [.. _sequences];
                }
            }
        }

        /// <summary>送られてきた通知（つながった分。断ったものも入る）。</summary>
        public IReadOnlyList<AgvNotification> Attempted
        {
            get
            {
                lock (_lock)
                {
                    return [.. _attempted];
                }
            }
        }

        /// <summary>取りに来たときに渡された番号（つながらなかった回も入る）。</summary>
        public IReadOnlyList<long> Polled
        {
            get
            {
                lock (_lock)
                {
                    return [.. _polled];
                }
            }
        }

        public void Push(CommandBatch batch) => _batches.Writer.TryWrite(batch);

        /// <summary>次の応答を、JSON が壊れているものにする。</summary>
        public void PushBroken() => _batches.Writer.TryWrite(null);

        public async Task<CommandBatch> GetCommandsAsync(long lastReceived, CancellationToken cancellationToken)
        {
            bool fail;
            lock (_lock)
            {
                _polled.Add(lastReceived);
                fail = _pollFailures > 0;
                if (fail)
                {
                    _pollFailures--;
                }

                SignalReached();
            }

            if (fail)
            {
                throw new HttpRequestException("つながらない");
            }

            return await _batches.Reader.ReadAsync(cancellationToken) ?? throw new JsonException("壊れた応答");
        }

        public Task<AgvPosition?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult(position);

        public Task<NotifyResult> NotifyAsync(AgvNotification notification, long sequence, CancellationToken cancellationToken)
        {
            lock (_lock)
            {
                if (_notifyFailures > 0)
                {
                    _notifyFailures--;
                    throw new HttpRequestException("つながらない");
                }

                _attempted.Add(notification);
                if (_rejections > 0)
                {
                    _rejections--;
                    return Task.FromResult(NotifyResult.Rejected);
                }

                _notified.Add(notification);
                _sequences.Add(sequence);
                SignalReached();
                return Task.FromResult(NotifyResult.Accepted);
            }
        }

        /// <summary>受け付けた通知が count 件になるまで待つ。AGV が時刻を待っていたら、そのぶん時刻を進める。</summary>
        public async Task WaitForAsync(int count, SignalingClock clock)
        {
            if (!await clock.AdvanceUntilAsync(WhenReached(() => _notified.Count >= count)))
            {
                Assert.Fail($"通知が {count} 件になりませんでした（{Notified.Count} 件：{string.Join(", ", Notified)}）。");
            }
        }

        /// <summary>コマンドを取りに来た回数が count 回になるまで待つ。AGV が時刻を待っていたら、そのぶん時刻を進める。</summary>
        public async Task WaitForPollsAsync(int count, SignalingClock clock)
        {
            if (!await clock.AdvanceUntilAsync(WhenReached(() => _polled.Count >= count)))
            {
                Assert.Fail($"コマンドを取りに来た回数が {count} 回になりませんでした（{Polled.Count} 回）。");
            }
        }

        /// <summary>条件が成り立ったら終わる Task（もう成り立っていれば、終わった Task）。条件は、ロックの中で確かめる。</summary>
        private Task WhenReached(Func<bool> reached)
        {
            lock (_lock)
            {
                if (reached())
                {
                    return Task.CompletedTask;
                }

                var signal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _waiters.Add((reached, signal));
                return signal.Task;
            }
        }

        /// <summary>条件が成り立った待ちに合図する（ロックの中で呼ぶ）。</summary>
        private void SignalReached()
        {
            foreach (var (_, signal) in _waiters.Where(w => w.Reached()))
            {
                signal.TrySetResult();
            }
        }
    }
}
