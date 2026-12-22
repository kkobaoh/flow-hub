namespace FlowHub.Dispatching.Contracts;

/// <summary>
/// 配車にある、まだ終わっていない搬送の受け渡しの相手を答える（受け渡しの相手の登録が、受け渡しパネルを変えてよいかを確かめるのに使う）。
/// </summary>
public interface ITransportPartnerUsage
{
    /// <summary>
    /// まだ終わっていない搬送（割り当て待ちも、割り当てたあとも、中断したものも）のどれかが、その受け渡しの相手を搬送元か搬送先にしているか。
    /// </summary>
    /// <param name="endpoint">受け渡しの相手の参照（搬送の頼みの搬送元・搬送先と同じ値）。</param>
    bool HasTransportWith(string endpoint);
}
