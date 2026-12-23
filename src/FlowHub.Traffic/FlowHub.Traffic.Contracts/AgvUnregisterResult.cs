namespace FlowHub.Traffic.Contracts;

/// <summary>AGV を、動かす AGV から外した結果。</summary>
public enum AgvUnregisterResult
{
    Unregistered,

    /// <summary>切り離しでない（外していない）。</summary>
    NotDetached,

    /// <summary>動かす AGV に入っていない。</summary>
    NotFound,
}
