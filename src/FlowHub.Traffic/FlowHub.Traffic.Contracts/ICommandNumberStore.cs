namespace FlowHub.Traffic.Contracts;

/// <summary>
/// AGV ごとの、次に付けるコマンドの番号の保存場所。システムを再起動しても、番号を 1 に戻さず続きから数えるために使う。
/// </summary>
public interface ICommandNumberStore
{
    /// <summary>次に付ける番号。まだ番号を付けたことがなければ 1。</summary>
    long NextNumberOf(AgvSerialNumber id);

    /// <summary>次に付ける番号を保存する。</summary>
    void Save(AgvSerialNumber id, long nextNumber);
}
