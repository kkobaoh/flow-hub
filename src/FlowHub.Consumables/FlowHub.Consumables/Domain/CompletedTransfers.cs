using FlowHub.Dispatching.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>
/// 受け渡しの完了を受けた搬送の覚え。同じ完了の知らせが重なって届いたときに、2回目を見分けるために使う
/// （docs/domain/system.md「外部とのやり取りと、再起動の決まり」）。新しいほうから決まった数だけ覚え、古いものから忘れる。
/// </summary>
/// <param name="capacity">覚えておく数（1以上）。</param>
internal sealed class CompletedTransfers(int capacity) : RecentKeys<TransportId>(capacity);

/// <summary>
/// 受け渡しの許可の頼みを受けた、搬送と積むか降ろすかの組の覚え。同じ頼みが重なって届いたときに、2回目を見分けるために使う
/// （基本の原則3。中身の違う許可を2回出さない）。新しいほうから決まった数だけ覚え、古いものから忘れる。
/// </summary>
/// <param name="capacity">覚えておく数（1以上）。</param>
internal sealed class HandledPermissionRequests(int capacity) : RecentKeys<(TransportId Transport, TransferSide Side)>(capacity);

/// <summary>
/// 新しいほうから決まった数だけ覚え、古いものから忘れる、重なった知らせを見分けるための覚え。
/// </summary>
internal abstract class RecentKeys<TKey>
    where TKey : notnull
{
    private readonly int _capacity;
    private readonly HashSet<TKey> _known = [];
    private readonly Queue<TKey> _order = new();

    /// <param name="capacity">覚えておく数（1以上）。</param>
    protected RecentKeys(int capacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
    }

    public bool Contains(TKey key) => _known.Contains(key);

    /// <summary>覚える（もう覚えていれば、何もしない）。</summary>
    /// <returns>新しく覚えたか（もう覚えていたら false）。</returns>
    public bool Add(TKey key)
    {
        if (!_known.Add(key))
        {
            return false;
        }

        _order.Enqueue(key);
        while (_order.Count > _capacity)
        {
            _known.Remove(_order.Dequeue());
        }

        return true;
    }

    /// <summary>今の中身の写しを取り、写しに戻す処理を返す（保存に失敗したときに戻すため。2026-12-21）。</summary>
    public Action Snapshot()
    {
        var known = new HashSet<TKey>(_known, _known.Comparer);
        var order = _order.ToArray();
        return () =>
        {
            StateCopies.Refill(_known, known);
            _order.Clear();
            foreach (var key in order)
            {
                _order.Enqueue(key);
            }
        };
    }
}
