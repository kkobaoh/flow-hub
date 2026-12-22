namespace FlowHub.Consumables.Domain;

/// <summary>
/// 台帳の中身の写しを、もとの入れ物に戻す（保存に失敗したときに、最後に残せた状態へ戻すため。2026-12-21）。
/// 中の値は変えられない record なので、入れ物を写すだけでよい。
/// </summary>
internal static class StateCopies
{
    public static void Refill<TKey, TValue>(Dictionary<TKey, TValue> target, Dictionary<TKey, TValue> saved)
        where TKey : notnull
    {
        target.Clear();
        foreach (var (key, value) in saved)
        {
            target[key] = value;
        }
    }

    public static void Refill<T>(HashSet<T> target, HashSet<T> saved)
    {
        target.Clear();
        target.UnionWith(saved);
    }
}
