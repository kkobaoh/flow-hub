using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// ロックの中の書き込みをためておき、<see cref="Flush"/> で1つの束（<see cref="IConsumablesPersistence.SaveTogether"/>）として残す
/// （変わったものの束を1回で渡す。R13。2026-12-21）。ロックの中でだけ使う（ロックが、ためる・残すの順番を守る）。
/// </summary>
/// <param name="persistence">保存先。DB を使わないとき（null）は、ためた書き込みを捨てる。</param>
internal sealed class PendingWrites(IConsumablesPersistence? persistence)
{
    private readonly List<Action<IConsumablesPersistence>> _pending = [];

    public void Add(Action<IConsumablesPersistence> write) => _pending.Add(write);

    /// <summary>ためた書き込みを、1つの束で残す。残せても残せなくても、ためたものは捨てる（残せなければ例外をそのまま返す）。</summary>
    /// <param name="alsoInside">同じ束の中で、最後に行う書き込み（これまでの動きなど。なければ null）。</param>
    public void Flush(Action? alsoInside)
    {
        if (_pending.Count == 0 && alsoInside is null)
        {
            return;
        }

        Action<IConsumablesPersistence>[] writes = [.. _pending];
        _pending.Clear();
        if (persistence is null)
        {
            alsoInside?.Invoke();
            return;
        }

        persistence.SaveTogether(() =>
        {
            foreach (var write in writes)
            {
                write(persistence);
            }

            alsoInside?.Invoke();
        });
    }

    /// <summary>ためた書き込みを、残さずに捨てる（状態を戻したとき）。</summary>
    public void Discard() => _pending.Clear();
}
