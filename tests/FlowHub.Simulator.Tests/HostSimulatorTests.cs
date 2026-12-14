using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Simulator.Tests;

/// <summary>
/// 仮の上位（上位システムの代わり）。上位の URL の代わりに、プロセスの中で報告を受けて覚える。開発のとき、画面なしでも搬送を頼めるように、頼みを出す入り口を持つ。
/// </summary>
public sealed class HostSimulatorTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly WorkId W1 = new("W-1");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static HostReport Report(long sequence) => new(sequence, At, new HostOperationReport(HostOperationState.Started));

    /// <summary>上位との連携の窓口の代わり：渡された頼みを覚える。</summary>
    private sealed class RecordingLink : IHostWorkLink
    {
        public List<string> Calls { get; } = [];

        public Task<HostRequestAnswer> RequestTransportAsync(HostWorkTransportRequest request, CancellationToken cancellationToken)
        {
            Calls.Add($"request {request.Command}");
            return Task.FromResult<HostRequestAnswer>(new HostRequestAccepted(HostWaitingReason.OperationStopped));
        }

        public Task<HostCancelResult> CancelAsync(HostCommandId command, CancellationToken cancellationToken)
        {
            Calls.Add($"cancel {command}");
            return Task.FromResult(HostCancelResult.StoppingAfterTransfer);
        }

        public Task<HostTakenOutResult> ReportTakenOutAsync(WorkId work, CancellationToken cancellationToken)
        {
            Calls.Add($"takenOut {work}");
            return Task.FromResult(HostTakenOutResult.UnknownWork);
        }

        public IReadOnlyList<HostTransportStatus> Transports() => [];

        public IReadOnlyList<HostWorkLocation> WorkLocations() => [];

        public IReadOnlyList<HostAgvStatus> Agvs() => [];

        public HostSystemStatus SystemStatus() => new(HostOperationState.Stopped);
    }

    [Fact]
    public async Task 届いた報告を届いた順に覚える()
    {
        var host = new HostSimulator();

        await host.SendAsync(Report(1), Token);
        await host.SendAsync(Report(2), Token);

        Assert.Equal([Report(1), Report(2)], host.Received);
        Assert.Equal(2, host.Attempts);
    }

    [Fact]
    public async Task 覚えるのは新しいほうから決めた件数まで()
    {
        var host = new HostSimulator();

        for (var sequence = 1; sequence <= HostSimulator.Kept + 2; sequence++)
        {
            await host.SendAsync(Report(sequence), Token);
        }

        Assert.Equal(HostSimulator.Kept, host.Received.Count);
        Assert.Equal(3, host.Received[0].Sequence);
    }

    [Fact]
    public async Task 届かないことにすると報告も確かめも例外にして覚えない()
    {
        var host = new HostSimulator { Fail = true };

        await Assert.ThrowsAsync<IOException>(() => host.SendAsync(Report(1), Token));
        await Assert.ThrowsAsync<IOException>(() => host.CheckAsync(Token));

        Assert.Empty(host.Received);
        Assert.Equal(1, host.Attempts);
        Assert.Equal(1, host.Checks);
    }

    [Fact]
    public async Task 中身のない確かめは数えるだけで報告には入れない()
    {
        var host = new HostSimulator();

        await host.CheckAsync(Token);

        Assert.Equal(1, host.Checks);
        Assert.Empty(host.Received);
    }

    [Fact]
    public async Task 頼みを窓口へ渡し答えを返して後始末を呼ぶ()
    {
        var host = new HostSimulator();
        var link = new RecordingLink();
        var afterWork = 0;
        host.Attach(link, _ =>
        {
            afterWork++;
            return Task.CompletedTask;
        });

        var answer = await host.RequestTransportAsync(new HostWorkTransportRequest(C1, W1, WorkAcceptor.Device(new DeviceSerialNumber("FR0001"))), Token);
        var canceled = await host.CancelAsync(C1, Token);
        var takenOut = await host.ReportTakenOutAsync(W1, Token);

        Assert.Equal(new HostRequestAccepted(HostWaitingReason.OperationStopped), answer);
        Assert.Equal(HostCancelResult.StoppingAfterTransfer, canceled);
        Assert.Equal(HostTakenOutResult.UnknownWork, takenOut);
        Assert.Equal(["request C-1", "cancel C-1", "takenOut W-1"], link.Calls);
        Assert.Equal(3, afterWork); // 頼みのたびに、組み立ての後始末（イベントを届ける）をする
    }

    [Fact]
    public async Task 窓口をつなぐ前の頼みは契約違反()
    {
        var host = new HostSimulator();

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.CancelAsync(C1, Token));
    }

    [Fact]
    public void 窓口は一度だけつなぐ()
    {
        var host = new HostSimulator();
        host.Attach(new RecordingLink(), _ => Task.CompletedTask);

        Assert.Throws<InvalidOperationException>(() => host.Attach(new RecordingLink(), _ => Task.CompletedTask));
    }
}
