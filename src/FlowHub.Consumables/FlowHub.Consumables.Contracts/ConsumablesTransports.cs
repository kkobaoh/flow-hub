namespace FlowHub.Consumables.Contracts;

/// <summary>消耗品の管理が頼む搬送の決まりごと。</summary>
public static class ConsumablesTransports
{
    /// <summary>消耗品の搬送を頼むときの要求元。この要求元の搬送のイベントだけを扱う。</summary>
    public const string Requester = "consumables";
}
