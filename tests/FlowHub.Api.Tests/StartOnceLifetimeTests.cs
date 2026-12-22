using FlowHub.Api.Hosting;
using Microsoft.Extensions.Hosting;

namespace FlowHub.Api.Tests;

/// <summary>サービスの「始めた」を、時間のかかる起動の前に1回だけ伝える部品（製品化の P6）のテスト。</summary>
public sealed class StartOnceLifetimeTests
{
    private sealed class CountingLifetime : IHostLifetime
    {
        public int Started { get; private set; }

        public int Stopped { get; private set; }

        public Task WaitForStartAsync(CancellationToken cancellationToken)
        {
            Started++;
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Stopped++;
            return Task.CompletedTask;
        }
    }

    [Fact]
    public async Task 先に伝えたらホストが動き始めるときにはもう伝えない()
    {
        var inner = new CountingLifetime();
        var lifetime = new StartOnceLifetime(inner);

        await lifetime.WaitForStartAsync(TestContext.Current.CancellationToken);
        await lifetime.WaitForStartAsync(TestContext.Current.CancellationToken);
        await lifetime.StopAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, inner.Started);
        Assert.Equal(1, inner.Stopped);
    }
}
