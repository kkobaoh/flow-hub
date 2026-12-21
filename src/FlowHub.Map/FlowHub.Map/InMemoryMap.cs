using FlowHub.Map.Application;
using FlowHub.Map.Contracts;
using FlowHub.Map.Domain;
using FlowHub.Map.Infrastructure;

namespace FlowHub.Map;

/// <summary>
/// DB に残さないマップの窓口を作る（テストと、DB を使わない組み立てのため）。DB に残すものは <see cref="MapDatabase.OpenAsync"/> で開く。
/// </summary>
public static class InMemoryMap
{
    /// <summary>まだ何も公開していない、DB に残さないマップの窓口。</summary>
    public static IMapEditor Create() => new MapService(new InMemoryMapRepository());

    /// <summary>
    /// その版を 1 番として公開してある、DB に残さないマップの窓口（テストと、DB を使わない組み立ての下ごしらえ。待たずに作れる）。
    /// </summary>
    public static IMapEditor Create(MapSnapshot published)
    {
        ArgumentNullException.ThrowIfNull(published);
        var repository = new InMemoryMapRepository();
        var state = MapState.Empty.Publish(published);
        repository.SaveVersion(state.Version, published);
        return new MapService(repository, state);
    }
}
