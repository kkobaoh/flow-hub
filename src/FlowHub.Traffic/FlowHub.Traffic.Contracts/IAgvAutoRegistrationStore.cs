namespace FlowHub.Traffic.Contracts;

/// <summary>
/// 未登録の AGV が初めて GET してきたときに、その AGV を、種類を決めないまま登録する保存場所。
/// </summary>
public interface IAgvAutoRegistrationStore
{
    /// <summary>種類を決めないまま、切り離しの AGV として登録する（もう登録してあれば、何もしない）。</summary>
    Task AddUnconfiguredAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken);
}
