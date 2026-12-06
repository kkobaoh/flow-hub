using FlowHub.Dispatching.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>
/// 受け渡しの完了を受けた搬送の覚え。同じ完了の知らせが重なって届いたときに、2回目を見分けるために使う
/// （docs/domain.md「外部とのやり取りと、再起動の決まり」）。新しいほうから決まった数だけ覚え、古いものから忘れる。
/// </summary>
internal sealed class CompletedTransfers
{
    private readonly int _capacity;
    private readonly HashSet<TransportId> _known = [];
    private readonly Queue<TransportId> _order = new();

    /// <param name="capacity">覚えておく数（1以上）。</param>
    public CompletedTransfers(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
    }

    public bool Contains(TransportId transport) => _known.Contains(transport);

    /// <summary>完了を受けたことを覚える（もう覚えていれば、何もしない）。</summary>
    public void Add(TransportId transport)
    {
        if (!_known.Add(transport))
        {
            return;
        }

        _order.Enqueue(transport);
        while (_order.Count > _capacity)
        {
            _known.Remove(_order.Dequeue());
        }
    }
}
