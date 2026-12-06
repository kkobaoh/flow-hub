namespace FlowHub.Consumables.Contracts;

/// <summary>
/// 消耗品の管理が、状態を進めたうえで、まだ送っていない外部（装置、ステーション、上位システム）への通信。
/// 呼び出す側は、自分のロックを外してから <see cref="SendAsync"/> で送る（ロックを持ったまま通信を待たないため）。
/// </summary>
/// <remarks>送るときの時間切れと、失敗したときの知らせは、消耗品の管理が受け持つ（失敗しても例外にはしない）。</remarks>
public sealed class OutboundCalls
{
    private readonly List<Func<CancellationToken, Task>> _calls = [];

    internal void Add(Func<CancellationToken, Task> send)
    {
        ArgumentNullException.ThrowIfNull(send);
        _calls.Add(send);
    }

    /// <summary>ためた通信を、ためた順に送る。送ったものは消すので、2回呼んでも同じ通信は2回出ない。</summary>
    public async Task SendAsync(CancellationToken cancellationToken)
    {
        Func<CancellationToken, Task>[] calls = [.. _calls];
        _calls.Clear();
        foreach (var send in calls)
        {
            await send(cancellationToken).ConfigureAwait(false);
        }
    }
}
