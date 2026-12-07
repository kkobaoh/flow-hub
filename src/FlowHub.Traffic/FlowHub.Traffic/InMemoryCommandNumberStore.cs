using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic;

/// <summary>
/// 次に付けるコマンドの番号を、メモリーの中にだけ持つ（DB を使わないとき。再起動すると 1 に戻る）。
/// </summary>
public sealed class InMemoryCommandNumberStore : ICommandNumberStore
{
    private readonly Dictionary<AgvSerialNumber, long> _numbers = [];
    private readonly Lock _lock = new();

    public long NextNumberOf(AgvSerialNumber id)
    {
        lock (_lock)
        {
            return _numbers.GetValueOrDefault(id, 1);
        }
    }

    public void Save(AgvSerialNumber id, long nextNumber)
    {
        lock (_lock)
        {
            _numbers[id] = nextNumber;
        }
    }
}
