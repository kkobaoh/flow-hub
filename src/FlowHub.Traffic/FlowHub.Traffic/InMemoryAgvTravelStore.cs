using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic;

/// <summary>
/// AGV ごとの走行を、メモリーの中にだけ持つ（DB を使わないとき。再起動すると消える）。
/// </summary>
public sealed class InMemoryAgvTravelStore : IAgvTravelStore
{
    private readonly Dictionary<AgvSerialNumber, string> _travels = [];
    private readonly Lock _lock = new();

    public IReadOnlyDictionary<AgvSerialNumber, string> LoadTravels()
    {
        lock (_lock)
        {
            return new Dictionary<AgvSerialNumber, string>(_travels);
        }
    }

    public void SaveTravels(IReadOnlyDictionary<AgvSerialNumber, string> travels)
    {
        ArgumentNullException.ThrowIfNull(travels);
        lock (_lock)
        {
            foreach (var (id, travel) in travels)
            {
                _travels[id] = travel;
            }
        }
    }
}
