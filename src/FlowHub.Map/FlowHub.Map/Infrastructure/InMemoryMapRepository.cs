using FlowHub.Map.Application;
using FlowHub.Map.Contracts;
using FlowHub.Map.Domain;

namespace FlowHub.Map.Infrastructure;

/// <summary>
/// マップを残す先（メモリーの中）。DB を使わないときに使う。プロセスが終われば消える。
/// </summary>
/// <remarks>
/// ロックは使わない。版と高さの部分は <see cref="MapService"/> の版と高さの処理役だけが、下書きの部分は下書きの処理役だけが、1件ずつ順に呼ぶ
/// （起動のときの <see cref="LoadAsync"/> は、どちらの処理役も動き出す前に呼ぶ）。
/// </remarks>
internal sealed class InMemoryMapRepository : IMapRepository
{
    private readonly SortedDictionary<int, MapSnapshot> _versions = [];
    private readonly Dictionary<PanelId, CarrierHeightSetting> _heights = [];
    private readonly Dictionary<PanelId, DateTimeOffset> _clearedAt = [];
    private MapDraftState _draft = new(0, DraftContent.None);

    public Task<StoredMap> LoadAsync(CancellationToken cancellationToken)
    {
        StoredVersion latest = _versions.Count == 0
            ? new NoPublishedVersion()
            : new PublishedVersion(_versions.Keys.Last(), _versions.Values.Last());
        return Task.FromResult(new StoredMap(latest, new Dictionary<PanelId, CarrierHeightSetting>(_heights), new Dictionary<PanelId, DateTimeOffset>(_clearedAt)));
    }

    public void SaveVersion(int version, MapSnapshot snapshot)
    {
        _versions.Add(version, snapshot);
    }

    public void SaveCarrierHeight(PanelId panel, CarrierHeightChange change)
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

    public MapDraftState ReadDraft()
    {
        return _draft;
    }

    public void WriteDraft(MapDraftState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        _draft = state;
    }

    public Task<IReadOnlyList<int>> GetPublishedVersionsAsync(CancellationToken cancellationToken)
    {
        return Task.FromResult<IReadOnlyList<int>>([.. _versions.Keys]);
    }
}
