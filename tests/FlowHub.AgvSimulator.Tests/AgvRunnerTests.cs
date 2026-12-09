using System.Threading.Channels;
using FlowHub.Simulator.Tests;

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
        var logs = new List<string>();
        var (server, clock, run, cancel) = StartRunner(position: null, log: message =>
        {
            lock (logs)
            {
                logs.Add(message);
            }
        });
        try
        {
            server.Push(new CommandBatch([new PositionResetCommand(7, "A", 90)], 7, []));
            await server.WaitForAsync(3, clock);
            await Task.Delay(50, TestContext.Current.CancellationToken); // 送ったあとにログを書くので、少し待つ

            lock (logs)
            {
                Assert.Contains(logs, l => l.Contains("AG0001", StringComparison.Ordinal) && l.Contains("コマンド 7", StringComparison.Ordinal) && l.Contains("positionReset", StringComparison.Ordinal));
                Assert.Contains(logs, l => l.Contains("AG0001", StringComparison.Ordinal) && l.Contains("""{"type":"positionResetCompleted","number":7}""", StringComparison.Ordinal));
            }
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
            Assert.True(clock.Now >= Start.AddSeconds(4), $"回転を {clock.Now - Start} で終えた");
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

    private static (FakeServer Server, ManualTimeProvider Clock, Task Run, CancellationTokenSource Cancel) StartRunner(
        AgvPosition? position, int failFirstNotifications = 0, Action<string>? log = null)
    {
        var clock = new ManualTimeProvider(Start);
        var server = new FakeServer(position, failFirstNotifications);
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

    private sealed class FakeServer(AgvPosition? position, int failFirstNotifications) : IAgvServer
    {
        private readonly Channel<CommandBatch> _batches = Channel.CreateUnbounded<CommandBatch>();
        private readonly List<AgvNotification> _notified = [];
        private readonly List<long> _polled = [];
        private int _failures = failFirstNotifications;

        public IReadOnlyList<AgvNotification> Notified
        {
            get
            {
                lock (_notified)
                {
                    return [.. _notified];
                }
            }
        }

        public IReadOnlyList<long> Polled
        {
            get
            {
                lock (_polled)
                {
                    return [.. _polled];
                }
            }
        }

        public void Push(CommandBatch batch) => _batches.Writer.TryWrite(batch);

        public async Task<CommandBatch> GetCommandsAsync(long lastReceived, CancellationToken cancellationToken)
        {
            lock (_polled)
            {
                _polled.Add(lastReceived);
            }

            return await _batches.Reader.ReadAsync(cancellationToken);
        }

        public Task<AgvPosition?> GetPositionAsync(CancellationToken cancellationToken) => Task.FromResult(position);

        public Task<NotifyResult> NotifyAsync(AgvNotification notification, CancellationToken cancellationToken)
        {
            if (Interlocked.Decrement(ref _failures) >= 0)
            {
                throw new HttpRequestException("つながらない");
            }

            lock (_notified)
            {
                _notified.Add(notification);
            }

            return Task.FromResult(NotifyResult.Accepted);
        }

        /// <summary>通知が count 件になるまで、時刻を少しずつ進めて待つ（タイマーを作るのと時刻を進めるのが前後しても進むように）。</summary>
        public async Task WaitForAsync(int count, ManualTimeProvider clock)
        {
            for (var i = 0; i < 500; i++)
            {
                if (Notified.Count >= count)
                {
                    return;
                }

                await Task.Delay(5, TestContext.Current.CancellationToken);
                clock.Advance(TimeSpan.FromMilliseconds(100));
            }

            Assert.Fail($"通知が {count} 件になりませんでした（{Notified.Count} 件：{string.Join(", ", Notified)}）。");
        }
    }
}
