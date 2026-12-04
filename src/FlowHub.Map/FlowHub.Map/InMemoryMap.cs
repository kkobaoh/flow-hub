using FlowHub.Map.Application;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;

namespace FlowHub.Map;

/// <summary>
/// DB に残さないマップの窓口を作る（テストと、DB を使わない組み立てのため）。DB に残すものは <see cref="MapDatabase.OpenAsync"/> で開く。
/// </summary>
public static class InMemoryMap
{
    /// <summary>まだ何も公開していない、DB に残さないマップの窓口。</summary>
    public static IMapEditor Create() => new MapService(new InMemoryMapRepository());
}
