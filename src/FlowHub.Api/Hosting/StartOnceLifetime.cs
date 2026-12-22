namespace FlowHub.Api.Hosting;

/// <summary>
/// 「始めた」を、1回だけ伝える。Windows は、サービスが 30秒 のうちに「始めた」と伝えないと、起動の失敗とみなして止める。
/// FlowHub は DB を読んでからホストを動かすので、読む前に伝え、あとでホストが同じことを頼んでも、2回は伝えない（製品化の P6）。
/// </summary>
internal sealed class StartOnceLifetime(IHostLifetime inner) : IHostLifetime
{
    private Task? _started;

    public Task WaitForStartAsync(CancellationToken cancellationToken) => _started ??= inner.WaitForStartAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => inner.StopAsync(cancellationToken);
}
