using System.Diagnostics.CodeAnalysis;
using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>
/// 補充の頼みと、入庫の予定の台帳（docs/domain/consumables.md「ステーション」）。品種ごとの「頼んで、まだ入庫されていない数」、
/// 前もって登録した「入庫する ID と品種の対応」、品種の対応なしに入庫した ID を持つ。
/// </summary>
internal sealed class ReplenishmentBook
{
    /// <summary>品種ごとの、補充を頼んで、まだ入庫されていない数。</summary>
    private readonly Dictionary<VarietyId, int> _outstanding = [];

    /// <summary>前もって登録された、入庫する予定の ID と品種の対応。</summary>
    private readonly Dictionary<ConsumableId, VarietyId> _expected = [];

    /// <summary>未登録の ID として入庫した（品種の対応がなかった）消耗品。新品と直したら、補充の入庫に数える。</summary>
    private readonly HashSet<ConsumableId> _arrivedUnregistered = [];

    /// <summary>まだ入庫されていない数が変わった品種と、品種の対応なしに入庫したかが変わった消耗品（保存するまで覚える）。</summary>
    private readonly HashSet<VarietyId> _changedVarieties = [];
    private readonly HashSet<ConsumableId> _changedConsumables = [];

    /// <summary>
    /// まだ入庫されていない数が変わった品種と、その数を取り出す（取り出したら忘れる）。待ちはじめた時刻には <paramref name="now"/> を入れる
    /// （0 から増えた品種なら、それが待ちはじめ。もう待っていた品種の時刻は、残す側と見張る側が、前の時刻のまま使う）。
    /// </summary>
    public IReadOnlyList<OutstandingReplenishment> TakeChangedOutstanding(DateTimeOffset now)
    {
        OutstandingReplenishment[] changed = [.. _changedVarieties.Select(v => new OutstandingReplenishment(v, Outstanding(v), now))];
        _changedVarieties.Clear();
        return changed;
    }

    /// <summary>品種の対応なしに入庫したかが変わった消耗品を取り出す（取り出したら忘れる）。</summary>
    public IReadOnlyList<ConsumableId> TakeChangedConsumables()
    {
        ConsumableId[] changed = [.. _changedConsumables];
        _changedConsumables.Clear();
        return changed;
    }

    /// <summary>品種の対応なしに入庫したものとして覚えているか。</summary>
    public bool IsArrivedUnregistered(ConsumableId id) => _arrivedUnregistered.Contains(id);

    /// <summary>起動したときに、残してあった数を戻す（変わったものとしては覚えない）。</summary>
    public void RestoreOutstanding(VarietyId variety, int count) => _outstanding[variety] = count;

    /// <summary>起動したときに、品種の対応なしに入庫したことを戻す。</summary>
    public void RestoreArrivedUnregistered(ConsumableId id) => _arrivedUnregistered.Add(id);

    // ---- 補充の頼み ----

    /// <summary>
    /// 補充を頼む数を決める。今足りない数から、頼んでまだ入庫されていない数を引いたぶんだけ頼む。
    /// 頼むなら、まだ入庫されていない数を、今足りない数にする。
    /// </summary>
    /// <param name="shortage">今足りない数（1以上）。</param>
    /// <returns>新しく頼む数。頼まなくてよければ 0。</returns>
    public int Request(VarietyId variety, int shortage)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(shortage);
        var more = shortage - _outstanding.GetValueOrDefault(variety);
        if (more <= 0)
        {
            return 0;
        }

        _outstanding[variety] = shortage;
        _changedVarieties.Add(variety);
        return more;
    }

    /// <summary>補充を頼んだ品種が1個入庫した。まだ入庫されていない数を1つ減らす（頼んでいなければ、何もしない）。</summary>
    public void NoteReplenished(VarietyId variety)
    {
        if (!_outstanding.TryGetValue(variety, out var outstanding))
        {
            return;
        }

        if (outstanding > 1)
        {
            _outstanding[variety] = outstanding - 1;
        }
        else
        {
            _outstanding.Remove(variety);
        }

        _changedVarieties.Add(variety);
    }

    /// <summary>
    /// その品種の、まだ入庫されていない数を 0 に戻す（画面から。頼みが失われたとき。次の判断で、足りない数をまた頼む）。
    /// </summary>
    /// <returns>戻したか（もう 0 なら、何もしない）。</returns>
    public bool ResetOutstanding(VarietyId variety)
    {
        if (!_outstanding.Remove(variety))
        {
            return false;
        }

        _changedVarieties.Add(variety);
        return true;
    }

    /// <summary>その品種の、頼んでまだ入庫されていない数。</summary>
    public int Outstanding(VarietyId variety) => _outstanding.GetValueOrDefault(variety);

    /// <summary>すべての品種の、頼んでまだ入庫されていない数の合計。</summary>
    public int TotalOutstanding => _outstanding.Values.Sum();

    // ---- 入庫の予定 ----

    public bool IsExpected(ConsumableId id) => _expected.ContainsKey(id);

    /// <summary>入庫の予定を加える。</summary>
    /// <exception cref="InvalidOperationException">その ID の予定が、もうあるとき。</exception>
    public void Expect(ConsumableId id, VarietyId variety)
    {
        if (!_expected.TryAdd(id, variety))
        {
            throw new InvalidOperationException($"入庫の予定 {id} はすでに登録されています。");
        }
    }

    /// <summary>入庫の予定を取り消す。</summary>
    /// <returns>予定があったか。</returns>
    public bool CancelExpectation(ConsumableId id) => _expected.Remove(id);

    /// <summary>入庫した ID の予定を取り出す（予定からは外す）。</summary>
    /// <returns>予定があったか（あったら、その品種）。</returns>
    public bool TakeExpected(ConsumableId id, [NotNullWhen(true)] out VarietyId? variety) => _expected.Remove(id, out variety);

    /// <summary>その品種の、入庫の予定の ID（ID の順）。</summary>
    public IReadOnlyList<ConsumableId> ExpectedOf(VarietyId variety) =>
        [.. _expected.Where(e => e.Value == variety).Select(e => e.Key).OrderBy(id => id.Value, StringComparer.Ordinal)];

    /// <summary>品種を消した。その品種の入庫の予定と、補充の頼みの数を消す。</summary>
    public void ForgetVariety(VarietyId variety)
    {
        foreach (var id in ExpectedOf(variety))
        {
            _expected.Remove(id);
        }

        _outstanding.Remove(variety);
        _changedVarieties.Add(variety);
    }

    // ---- 品種の対応なしに入庫したもの ----

    public void NoteArrivedUnregistered(ConsumableId id)
    {
        _arrivedUnregistered.Add(id);
        _changedConsumables.Add(id);
    }

    /// <summary>品種の対応なしに入庫したものとして覚えていたら、忘れる。</summary>
    /// <returns>覚えていたか。</returns>
    public bool ForgetArrivedUnregistered(ConsumableId id)
    {
        var forgot = _arrivedUnregistered.Remove(id);
        if (forgot)
        {
            _changedConsumables.Add(id);
        }

        return forgot;
    }
    /// <summary>今の中身の写しを取り、写しに戻す処理を返す（保存に失敗したときに戻すため。2026-12-21）。</summary>
    public Action Snapshot()
    {
        var outstanding = new Dictionary<VarietyId, int>(_outstanding, _outstanding.Comparer);
        var expected = new Dictionary<ConsumableId, VarietyId>(_expected, _expected.Comparer);
        var arrivedUnregistered = new HashSet<ConsumableId>(_arrivedUnregistered, _arrivedUnregistered.Comparer);
        var changedVarieties = new HashSet<VarietyId>(_changedVarieties, _changedVarieties.Comparer);
        var changedConsumables = new HashSet<ConsumableId>(_changedConsumables, _changedConsumables.Comparer);
        return () =>
        {
            StateCopies.Refill(_outstanding, outstanding);
            StateCopies.Refill(_expected, expected);
            StateCopies.Refill(_arrivedUnregistered, arrivedUnregistered);
            StateCopies.Refill(_changedVarieties, changedVarieties);
            StateCopies.Refill(_changedConsumables, changedConsumables);
        };
    }

}
