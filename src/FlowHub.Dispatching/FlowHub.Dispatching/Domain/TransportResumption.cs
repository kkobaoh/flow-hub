namespace FlowHub.Dispatching.Domain;

/// <summary>搬送の一時停止の外し方。</summary>
internal static class TransportResumption
{
    /// <summary>
    /// 一時停止の理由を外して、続きのコマンドを返す。理由がすべて外れて移動の段階なら、もう一度行き先へ向かわせる
    /// （停止中に待機パネルへ動かしたり、その場に止めたりして、行き先を上書きしたかもしれないため）。
    /// </summary>
    public static IReadOnlyList<TransportAction> Resume(Transport transport, PauseReason reason)
    {
        ArgumentNullException.ThrowIfNull(transport);
        var actions = transport.RemovePause(reason);
        return actions.Count == 0 && !transport.IsPaused && transport.CurrentMove() is { } move ? [move] : actions;
    }
}
