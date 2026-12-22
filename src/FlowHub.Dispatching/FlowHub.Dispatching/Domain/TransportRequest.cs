using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>
/// 受け渡しをする場所。受け渡しパネルと、その先の相手（装置やステーション）。
/// </summary>
/// <param name="Panel">受け渡しパネル。</param>
/// <param name="Endpoint">受け渡しの相手（装置やステーション）の参照。配車にとっては中身のわからない値。</param>
internal sealed record TransferPoint(PanelId Panel, string Endpoint);

/// <summary>
/// 搬送の要求（1往復ぶん）。配車は、運ぶものを知らない。
/// </summary>
/// <param name="Requester">頼んだ側。</param>
/// <param name="CargoRefs">運ぶものの参照。配車にとっては中身のわからない値。</param>
/// <param name="Source">搬送元（積み込む場所）。</param>
/// <param name="Destination">搬送先（降ろす場所）。</param>
/// <param name="Carrier">求めるキャリアの種類。</param>
/// <param name="Priority">優先度（生産を止めないための順位）。待ち行列は、必要時刻より先に優先度で並べる。</param>
/// <param name="NeededBy">必要時刻。待ち行列の並べ方に使う。</param>
/// <param name="FromAgv">AGV 自身が搬送元なら、その AGV（積み込みを飛ばして、搬送先へ向かう。その AGV にだけ割り当てる）。</param>
/// <param name="CargoRemains">降ろしたあとも、まだ積んだままか（一部だけ届けるとき）。</param>
/// <param name="LoadedBy">AGV 自身が搬送元なら、そのものを積んだ、取りやめた搬送。</param>
internal sealed record TransportRequest(
    string Requester,
    IReadOnlyList<string> CargoRefs,
    TransferPoint Source,
    TransferPoint Destination,
    CarrierTypeId Carrier,
    TransportPriority Priority,
    DateTimeOffset NeededBy,
    AgvSerialNumber? FromAgv = null,
    bool CargoRemains = false,
    TransportId? LoadedBy = null);
