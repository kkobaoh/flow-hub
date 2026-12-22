namespace FlowHub.Traffic.Contracts;

/// <summary>
/// 未登録の AGV が初めて GET してきたときに、その AGV を、種類を決めないまま登録する保存場所。
/// </summary>
public interface IAgvAutoRegistrationStore
{
    /// <summary>種類を決めないまま、切り離しの AGV として登録する（もう登録してあれば、何もしない）。</summary>
    Task AddUnconfiguredAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken);
}

/// <summary>AGV を、動かす AGV から外した結果。</summary>
public enum AgvUnregisterResult
{
    Unregistered,

    /// <summary>切り離しでない（外していない）。</summary>
    NotDetached,

    /// <summary>動かす AGV に入っていない。</summary>
    NotFound,
}
