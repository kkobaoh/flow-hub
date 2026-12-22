using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>
/// 搬送を進めるために、配車がほかのコンテキストに頼むことや知らせること。
/// </summary>
internal abstract record TransportAction;

/// <summary>交通整理に頼む：AGV をパネルへ動かす。</summary>
internal sealed record MoveAgv(AgvSerialNumber Agv, PanelId To) : TransportAction;

/// <summary>交通整理に頼む：キャリアを下げる（高さは交通整理がマップの設定から読む）。</summary>
internal sealed record LowerCarrier(AgvSerialNumber Agv) : TransportAction;

/// <summary>交通整理に頼む：キャリアを上げる。</summary>
internal sealed record RaiseCarrier(AgvSerialNumber Agv) : TransportAction;

/// <summary>イベントで知らせる：受け渡しの相手に、搬送の許可を出してほしい。</summary>
internal sealed record RequestTransferPermission(TransportId Transport, TransferPoint At, TransferSide Side) : TransportAction;

/// <summary>イベントで知らせる：搬送が完了した。</summary>
internal sealed record NotifyCompleted(TransportId Transport) : TransportAction;

/// <summary>イベントで知らせる：搬送を中断した（画面で知らせる）。</summary>
internal sealed record NotifyInterrupted(TransportId Transport) : TransportAction;

/// <summary>AGV を止める（搬送の取りやめ）。まだ渡していないコマンドを取り下げ、受け取ったコマンドを終えたところで止まる。</summary>
internal sealed record StopAgv(AgvSerialNumber Agv) : TransportAction;

/// <summary>割り当てたあとの搬送を取りやめたことを知らせる。</summary>
/// <param name="Loaded">AGV がものを積んだまま止まったか。</param>
/// <param name="CargoLost">受け渡しの途中で中断した搬送を取りやめたので、その受け渡しの消耗品の所在がわからなくなった。</param>
internal sealed record NotifyCanceled(TransportId Transport, AgvSerialNumber Agv, bool Loaded, bool CargoLost = false) : TransportAction;
