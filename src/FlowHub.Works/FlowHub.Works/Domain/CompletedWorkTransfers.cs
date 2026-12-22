using FlowHub.Dispatching.Contracts;

namespace FlowHub.Works.Domain;

/// <summary>
/// 完了を受けたワークの搬送の覚え（同じ完了が重なって届いたら「もう受けた」と答えるため）。決めた件数まで覚え、古いものから忘れる
/// （忘れた搬送の完了がまた届いたら、許可していない完了と同じに扱う）。消耗品の管理の覚えと同じ作り。
/// </summary>
internal sealed class CompletedWorkTransfers
{
    private readonly int _capacity;
    private readonly HashSet<TransportId> _known = [];
    private readonly Queue<TransportId> _order = new();

    /// <param name="capacity">覚えておく数（1以上）。</param>
    public CompletedWorkTransfers(int capacity)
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