using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic;

/// <summary>何も保存しない（DB を使わないとき。テスト用）。</summary>
public sealed class NoAgvAutoRegistrationStore : IAgvAutoRegistrationStore
{
    public static readonly NoAgvAutoRegistrationStore Instance = new();

    private NoAgvAutoRegistrationStore()
    {
    }

    public Task AddUnconfiguredAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken) => Task.CompletedTask;
}
