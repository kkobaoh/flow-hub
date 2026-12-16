namespace FlowHub.Dispatching.Contracts;

/// <summary>
/// 次に付ける搬送の番号の保存場所。システムを再起動しても、番号を 1 に戻さず続きから数えるために使う
/// （docs/domain/dispatching.md「搬送の番号」）。
/// </summary>
public interface ITransportNumberStore
{
    /// <summary>次に付ける番号。まだ番号を付けたことがなければ 1。</summary>
    long NextTransportNumber();

    /// <summary>次に付ける番号を保存する。</summary>
    void SaveNextTransportNumber(long nextNumber);
}

/// <summary>配車の DB（登録と、次に付ける搬送の番号）。</summary>
public interface IDispatchingStore : IDispatchingRegistry, ITransportNumberStore;
