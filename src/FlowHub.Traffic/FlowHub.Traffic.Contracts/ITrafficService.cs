using FlowHub.Map;
using FlowHub.Map.Contracts;

namespace FlowHub.Traffic.Contracts;

/// <summary>
/// 交通整理の窓口のうち、配車などほかのコンテキストから使うもの。
/// </summary>
public interface ITrafficService
{
    /// <summary>AGV の今の様子。</summary>
    AgvView GetAgv(AgvSerialNumber id);

    /// <summary>AGV の今の位置から、パネルまでの移動コスト（所要時間）。経路が見つからなければ null。予約は考えない。</summary>
    MoveEstimate EstimateMoveCost(AgvSerialNumber id, PanelId destination);

    /// <summary>ほかの AGV がそのパネルを予約しているか。</summary>
    bool IsReservedByOther(PanelId panel, AgvSerialNumber self);

    /// <summary>
    /// AGV をパネルへ動かす。全台の経路を計画し直し、パネルごとの通る順番を守らせて走らせる。着いたら <see cref="AgvArrived"/> で知らせる。
    /// </summary>
    /// <param name="neededBy">搬送の必要時刻（計画の順番に使う。早いほど先）。搬送のない移動（充電に向かうなど）は null で、搬送のあとにする。</param>
    /// <param name="correlationId">一連の流れの ID（例：搬送 ID）。このあとのイベントに付ける。</param>
    Task<MoveResult> MoveAgvAsync(AgvSerialNumber id, PanelId destination, MoveDeadline neededBy, string correlationId, CancellationToken cancellationToken);

    /// <summary>
    /// 搬送を割り当てた AGV を、搬送があることを覚えてから、パネルへ動かす（<see cref="SetHasTransportAsync"/> で <c>true</c> を知らせてから
    /// <see cref="MoveAgvAsync"/> で動かすのと同じ。全台の経路の計画は1回で済ませる）。もう行き先にいて動かさないときは、搬送があることで
    /// どかしてよいかが変わるので、全台の経路を計画し直す。
    /// </summary>
    /// <param name="neededBy">搬送の必要時刻（計画の順番に使う。早いほど先）。</param>
    /// <param name="correlationId">一連の流れの ID（例：搬送 ID）。このあとのイベントに付ける。</param>
    Task<MoveResult> MoveAgvForTransportAsync(AgvSerialNumber id, PanelId destination, MoveDeadline neededBy, string correlationId, CancellationToken cancellationToken);

    /// <summary>
    /// AGV を止める（搬送の取りやめなど）。行き先とまだ渡していないコマンドを取り下げ、AGV が受け取ったコマンドを終えたところで止まる。
    /// 止まったパネル以外の予約を外す。着いたことは知らせない。
    /// </summary>
    Task StopAgvAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken);

    /// <summary>キャリアを下げる。下がったら <see cref="CarrierLowered"/> で知らせる。</summary>
    Task LowerCarrierAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken);

    /// <summary>キャリアを上げる。上がったら <see cref="CarrierRaised"/> で知らせる。</summary>
    Task RaiseCarrierAsync(AgvSerialNumber id, string correlationId, CancellationToken cancellationToken);

    /// <summary>
    /// 通り道を塞いでいる行き先のない AGV を、待機パネルへどかしてよいか（システムの運転状態が停止の間は止める）。切り替えたら、全台の経路を計画し直し、
    /// ほかの入り口と同じ後始末（起きたことを知らせる、区間を渡す、待っているコマンドの要求を起こす、など）を通す。
    /// </summary>
    Task SetEvacuationEnabledAsync(bool enabled, CancellationToken cancellationToken);

    /// <summary>
    /// AGV に搬送があるかを知らせる（配車が、割り当てたときと、搬送を終えたときに呼ぶ）。搬送のある AGV は、行き先がなく待機中でも、
    /// 通り道を塞いでいる AGV として待機パネルへどかさない（搬送元や搬送先に着いてから、キャリアを下げるまでの間など）。
    /// 変わったら、全台の経路を計画し直し、ほかの入り口と同じ後始末を通す。
    /// </summary>
    /// <exception cref="InvalidOperationException">登録されていない AGV のとき。</exception>
    Task SetHasTransportAsync(AgvSerialNumber id, bool hasTransport, CancellationToken cancellationToken);

    /// <summary>
    /// コントロールステータスを切り替える。切り替えたら、全台の経路を計画し直す。
    /// マニュアルとロックに切り替えるときは、行き先と残りの経路を捨てる（着いたことは知らせない）。
    /// </summary>
    /// <param name="position">切り離しから切り替えるときに必須の位置。位置リセットを送り、完了の通知を受けたら切り替わる。</param>
    /// <param name="checkPermission">今のコントロールステータスを見て、切り替えてよいか確かめる（だめなら例外にする）。</param>
    /// <returns>切り替えを受け付けたか。位置のパネルをほかの AGV が予約していたら false。</returns>
    /// <exception cref="InvalidOperationException">切り替えの条件を満たさないとき。</exception>
    /// <exception cref="ArgumentException">切り離しから切り替えるのに、位置を指定していないとき。</exception>
    Task<bool> ChangeControlStatusAsync(AgvSerialNumber id, ControlStatus target, PositionReset position, Action<ControlStatus> checkPermission, CancellationToken cancellationToken);

    /// <summary>コントロールステータスを切り替える（今のステータスによる確かめはしない）。</summary>
    Task<bool> ChangeControlStatusAsync(AgvSerialNumber id, ControlStatus target, PositionReset position, CancellationToken cancellationToken);
}

/// <summary>パネルまでの移動コスト（所要時間）の見積もり。</summary>
public abstract record MoveEstimate
{
    /// <summary>経路が見つからない（位置がわからないときも）。</summary>
    public static MoveEstimate Unreachable { get; } = new UnreachableEstimate();

    public static MoveEstimate Of(TimeSpan duration) => new ReachableEstimate(duration);

    /// <summary>所要時間。行けなければ <see cref="TimeSpan.MaxValue"/>（並べるときに、一番うしろにするため）。</summary>
    public abstract TimeSpan DurationOrMax { get; }
}

/// <summary>経路が見つからない（位置がわからないときも）。</summary>
public sealed record UnreachableEstimate : MoveEstimate
{
    public override TimeSpan DurationOrMax => TimeSpan.MaxValue;
}

/// <summary>行ける。所要時間。</summary>
public sealed record ReachableEstimate(TimeSpan Duration) : MoveEstimate
{
    public override TimeSpan DurationOrMax => Duration;
}

/// <summary>AGV を動かすときの、搬送の必要時刻（全台の計画の順番に使う）。</summary>
public abstract record MoveDeadline
{
    /// <summary>搬送のない移動（充電に向かう、待機パネルへどくなど）。</summary>
    public static MoveDeadline None { get; } = new NoMoveDeadline();

    public static MoveDeadline At(DateTimeOffset neededBy) => new MoveNeededBy(neededBy);
}

/// <summary>搬送のない移動。</summary>
public sealed record NoMoveDeadline : MoveDeadline;

/// <summary>搬送の必要時刻。</summary>
public sealed record MoveNeededBy(DateTimeOffset Time) : MoveDeadline;

/// <summary>コントロールステータスを切り替えるときの、位置リセットの位置。</summary>
public abstract record PositionReset
{
    /// <summary>位置を指定しない（切り離しから戻すとき以外）。</summary>
    public static PositionReset None { get; } = new NoPositionReset();

    public static PositionReset To(PanelId panel, Heading heading) => new PositionResetTo(panel, heading);
}

/// <summary>位置を指定しない。</summary>
public sealed record NoPositionReset : PositionReset;

/// <summary>このパネルと向きに、位置リセットする。</summary>
public sealed record PositionResetTo(PanelId Panel, Heading Heading) : PositionReset;
