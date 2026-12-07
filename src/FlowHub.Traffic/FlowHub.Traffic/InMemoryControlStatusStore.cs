using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic;

/// <summary>
/// コントロールステータスを、メモリーの中にだけ持つ（DB を使わないとき。テスト用で、オートから始める）。
/// </summary>
public sealed class InMemoryControlStatusStore : IControlStatusStore
{
    private readonly Dictionary<AgvSerialNumber, ControlStatus> _statuses = [];
    private readonly Lock _lock = new();

    public ControlStatus StatusOf(AgvSerialNumber id)
    {
        lock (_lock)
        {
            return _statuses.GetValueOrDefault(id, ControlStatus.Auto);
        }
    }

    public void Save(AgvSerialNumber id, ControlStatus status)
    {
        lock (_lock)
        {
            _statuses[id] = status;
        }
    }
}
