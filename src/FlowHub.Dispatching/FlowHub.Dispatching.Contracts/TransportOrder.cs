using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Contracts;

/// <summary>
/// 受け渡しの向き。
/// </summary>
public enum TransferSide
{
    /// <summary>積み込み（搬送元で、相手からキャリアへ）。</summary>
    Load,

    /// <summary>降ろし（搬送先で、キャリアから相手へ）。</summary>
    Unload,
}

/// <summary>
/// 搬送の頼み（1往復ぶん）。配車は、運ぶものを知らない。
/// </summary>
/// <param name="Requester">頼んだ側。</param>
/// <param name="CargoRefs">運ぶものの参照。配車にとっては中身のわからない値。</param>
/// <param name="SourcePanel">搬送元の受け渡しパネル。</param>
/// <param name="SourceEndpoint">搬送元の受け渡しの相手（装置やステーション）の参照。</param>
/// <param name="DestinationPanel">搬送先の受け渡しパネル。</param>
/// <param name="DestinationEndpoint">搬送先の受け渡しの相手の参照。</param>
/// <param name="Carrier">求めるキャリアの種類。</param>
/// <param name="Priority">優先度（生産を止めないための順位）。必要時刻より先に比べる。</param>
/// <param name="NeededBy">必要時刻。</param>
public sealed record TransportOrder(
    string Requester,
    IReadOnlyList<string> CargoRefs,
    PanelId SourcePanel,
    string SourceEndpoint,
    PanelId DestinationPanel,
    string DestinationEndpoint,
    CarrierTypeId Carrier,
    TransportPriority Priority,
    DateTimeOffset NeededBy);

/// <summary>
/// AGV 自身を搬送元にした搬送の頼み（搬送を取りやめて、ものを積んだまま止まっている AGV に、届けるか返すかさせる）。
/// 積み込みを飛ばして、搬送先へ向かう。
/// </summary>
/// <param name="Requester">頼んだ側。</param>
/// <param name="CargoRefs">運ぶもの（AGV が積んでいるもの）の参照。</param>
/// <param name="LoadedBy">そのものを積んだ、取りやめた搬送（その AGV を指す。頼む側は AGV を知らなくてよい）。</param>
/// <param name="DestinationPanel">搬送先の受け渡しパネル。</param>
/// <param name="DestinationEndpoint">搬送先の受け渡しの相手の参照。</param>
/// <param name="Priority">優先度（生産を止めないための順位）。必要時刻より先に比べる。</param>
/// <param name="NeededBy">必要時刻。</param>
public sealed record AgvTransportOrder(
    string Requester,
    IReadOnlyList<string> CargoRefs,
    TransportId LoadedBy,
    PanelId DestinationPanel,
    string DestinationEndpoint,
    TransportPriority Priority,
    DateTimeOffset NeededBy)
{
    /// <summary>降ろしたあとも、まだ積んだままか（一部だけ届けるとき）。積んだままなら、続けて AGV 自身を搬送元にした搬送を頼める。</summary>
    public bool CargoRemains { get; init; }
}

/// <summary>AGV 自身を搬送元にした搬送の頼みの結果（受け付けたか、業務上の断りか）。</summary>
public abstract record AgvTransportRequestResult
{
    private AgvTransportRequestResult()
    {
    }

    /// <summary>受け付けた（待ち行列に入れた）。</summary>
    public sealed record Requested(TransportId Transport) : AgvTransportRequestResult;

    /// <summary>断った（何も変えていない）。わけを添える。</summary>
    public sealed record Refused(AgvTransportRefusal Reason) : AgvTransportRequestResult;
}

/// <summary>AGV 自身を搬送元にした搬送の頼みを、断ったわけ。</summary>
public enum AgvTransportRefusal
{
    /// <summary>
    /// 積んだまま止まっている AGV が、どこで止まるか（今いる、または走っていて最初に止まれる位置）がわからない。
    /// 搬送元を推測で決めないので、断る（位置がわかってから、頼み直す。基本の原則2。2026-12-17）。
    /// </summary>
    StopPositionUnknown,
}
