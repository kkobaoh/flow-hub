using FlowHub.Map.Application;
using FlowHub.Map.Contracts;

namespace FlowHub.Map.Infrastructure;

/// <summary>
/// マップを残す先（メモリーの中）。DB を使わないときに使う。プロセスが終われば消える。
/// </summary>
internal sealed class InMemoryMapRepository : IMapRepository
{
    private readonly Lock _lock = new();
    private readonly SortedDictionary<int, MapSnapshot> _versions = [];
    private readonly Dictionary<PanelId, CarrierHeightSetting> _heights = [];
    private readonly Dictionary<PanelId, DateTimeOffset> _clearedAt = [];
    private MapDraftState _draft = new(0, DraftContent.None);

    public Task<StoredMap> LoadAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            StoredVersion latest = _versions.Count == 0
                ? new NoPublishedVersion()
                : new PublishedVersion(_versions.Keys.Last(), _versions.Values.Last());
            return Task.FromResult(new StoredMap(latest, new Dictionary<PanelId, CarrierHeightSetting>(_heights), new Dictionary<PanelId, DateTimeOffset>(_clearedAt)));
        }
    }

    public void SaveVersion(int version, MapSnapshot snapshot)
    {
        lock (_lock)
        {
            _versions.Add(version, snapshot);
        }
    }

    public void SaveCarrierHeight(PanelId panel, CarrierHeightChange change)
    {
        lock (_lock)
        {
            switch (change)
            {
                case CarrierHeightSet set:
                    _heights[panel] = set.Setting;
                    _clearedAt.Remove(panel);
                    break;
                case CarrierHeightCleared:
                    _heights.Remove(panel);
                    _clearedAt.Remove(panel);
                    break;
                case CarrierHeightClearedAt cleared:
                    _heights.Remove(panel);
                    _clearedAt[panel] = cleared.At;
                    break;
                default:
                    throw new InvalidOperationException($"想定していないキャリアの高さの変え方です：{change}");
            }
        }
    }

    public MapDraftState ReadDraft()
    {
        lock (_lock)
        {
            return _draft;
        }
    }

    public void WriteDraft(MapDraftState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_lock)
        {
            _draft = state;
        }
    }

    public Task<IReadOnlyList<int>> GetPublishedVersionsAsync(CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            return Task.FromResult<IReadOnlyList<int>>([.. _versions.Keys]);
        }
    }
}
