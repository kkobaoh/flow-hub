using FlowHub.Dispatching.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// 受け渡しの相手の登録（Equipment）に渡す、配車にある搬送の受け渡しの相手。登録は配車より先に開くので、配車を作ったあとでつなぐ。
/// つなぐ前（初期データの投入など）は、配車が動いていないので、搬送はない。
/// </summary>
internal sealed class LateTransportPartnerUsage : ITransportPartnerUsage
{
    private ITransportPartnerUsage? _dispatching;

    /// <summary>配車をつなぐ（組み立てのときに1回）。</summary>
    public void Attach(ITransportPartnerUsage dispatching)
    {
        ArgumentNullException.ThrowIfNull(dispatching);
        if (Interlocked.CompareExchange(ref _dispatching, dispatching, null) is not null)
        {
            throw new InvalidOperationException("配車は、もうつないであります。");
        }
    }

    public bool HasTransportWith(string endpoint) => Volatile.Read(ref _dispatching) is { } dispatching && dispatching.HasTransportWith(endpoint);
}
