using FlowHub.Consumables.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Contracts;

// 消耗品のスタンダード（docs/domain/host-link.md「消耗品のスタンダード」）の、上位からの入れ物（プレート）の搬送の頼みと、報告と問い合わせの形。
// 頼みの重なり、取りやめ、運転の停止、報告の帳面、窓口のキーは、ワークのスタンダードと同じ決まり（同じ型を使う：HostCommandId、HostRequestAnswer、
// HostCancelResult、HostTransportProgress、HostWorkPlace、HostAgvStatus、HostSystemStatus）。

/// <summary>入れ物の頼みに添えた搬送元（添えなくてよい。添えなければ、このシステムが持つ所在から決める）。</summary>
public abstract record HostContainerSource
{
    private protected HostContainerSource()
    {
    }

    /// <summary>添えていない。</summary>
    public static HostContainerSource NotGiven { get; } = new ContainerSourceNotGiven();

    /// <summary>添えた（ステーションか装置）。</summary>
    public static HostContainerSource At(ContainerPlace place) => new ContainerSourceGiven(place);
}

/// <summary>搬送元を添えていない。</summary>
public sealed record ContainerSourceNotGiven : HostContainerSource
{
    internal ContainerSourceNotGiven()
    {
    }
}

/// <summary>搬送元を添えた。</summary>
public sealed record ContainerSourceGiven : HostContainerSource
{
    internal ContainerSourceGiven(ContainerPlace place)
    {
        ArgumentNullException.ThrowIfNull(place);
        Place = place;
    }

    public ContainerPlace Place { get; }
}

/// <summary>
/// 上位からの、消耗品の入れ物（プレート）の搬送の頼み（1つの頼み＝入れ物1つ）。docs/domain/host-link.md「消耗品のスタンダード」。
/// </summary>
/// <param name="Command">コマンド ID。</param>
/// <param name="Container">運ぶ入れ物の ID。</param>
/// <param name="Kind">入れ物の種類（プレートの種類。上位が添える）。</param>
/// <param name="Destination">搬送先（ステーションか装置）。</param>
public sealed record HostContainerTransportRequest(HostCommandId Command, ContainerId Container, PlateTypeId Kind, ContainerPlace Destination)
{
    /// <summary>搬送元（添えなければ、所在から決める。添えてあれば、所在と合うかを確かめる）。</summary>
    public HostContainerSource Source { get; init; } = HostContainerSource.NotGiven;

    /// <summary>優先度（1 が一番先。添えなければ順位なし。ワークの頼みと同じ物差し・同じ型）。</summary>
    public WorkPriority Priority { get; init; } = WorkPriority.None;

    /// <summary>必要時刻（添えなければ、頼みを受けた時刻）。</summary>
    public HostNeededBy NeededBy { get; init; } = HostNeededBy.NotGiven;
}

/// <summary>今ある、入れ物の搬送（上位の頼みで受けて、まだ終わっていないもの）。</summary>
/// <param name="Waiting">待っているわけ（進み具合が「待っている」のときだけ）。</param>
public sealed record HostContainerTransportStatus(
    HostCommandId Command, ContainerId Container, PlateTypeId Kind, HostWorkPlace Source, HostWorkPlace Destination, HostTransportProgress Progress, HostWaitingReason Waiting);

/// <summary>入れ物の所在。</summary>
public sealed record HostContainerLocation(ContainerId Container, PlateTypeId Kind, HostWorkPlace Place);

/// <summary>入れ物の搬送の進み具合（コマンド ID と、入れ物の ID を添える）。進み具合と待っているわけの決まりは、ワークの搬送の進み具合と同じ。</summary>
public sealed record HostContainerProgressReport : HostReportContent
{
    /// <param name="waiting">待っているわけ（進み具合が「待っている」のときだけ。ほかは <see cref="HostWaitingReason.NotWaiting"/>）。</param>
    /// <exception cref="ArgumentException">進み具合が「待っている」なのにわけがない、または「待っている」でないのにわけがあるとき。</exception>
    public HostContainerProgressReport(HostCommandId command, ContainerId container, HostTransportProgress progress, HostWaitingReason waiting)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(container);
        HostTransportProgressReport.RequireWaitingMatches(progress, waiting);
        Command = command;
        Container = container;
        Progress = progress;
        Waiting = waiting;
    }

    /// <summary>待っていない進み具合。</summary>
    public HostContainerProgressReport(HostCommandId command, ContainerId container, HostTransportProgress progress)
        : this(command, container, progress, HostWaitingReason.NotWaiting)
    {
    }

    public HostCommandId Command { get; }

    public ContainerId Container { get; }

    public HostTransportProgress Progress { get; }

    public HostWaitingReason Waiting { get; }
}

/// <summary>入れ物の所在の変化（入れ物の ID と、前の所在・今の所在）。</summary>
public sealed record HostContainerLocationReport(ContainerId Container, HostWorkPlace Before, HostWorkPlace After) : HostReportContent;

/// <summary>入れ物の ID の照合の結果：受け渡しで、約束と違う ID が届いた（約束した入れ物は所在不明にした）。</summary>
public sealed record HostContainerIdMismatchReport(HostCommandId Command, ContainerId Expected, ContainerId Reported) : HostReportContent;

/// <summary>
/// 上位との連携の窓口（消耗品のスタンダード）。上位からの入れ物の搬送の頼み・取りやめ・「物が外へ出た」の知らせを受け、問い合わせに答える。
/// 通信の形（JSON、HTTP）は、外部との窓口（Gateway）が受け持つ。
/// </summary>
public interface IHostConsumableLink
{
    /// <summary>搬送の頼み。受けたら配車へ頼み、断るならわけを返す。同じコマンド ID の頼みは、中身が同じなら前の答えを返す。</summary>
    Task<HostRequestAnswer> RequestTransportAsync(HostContainerTransportRequest request, CancellationToken cancellationToken);

    /// <summary>取りやめの頼み（画面の取りやめと同じ決まり）。</summary>
    Task<HostCancelResult> CancelAsync(HostCommandId command, CancellationToken cancellationToken);

    /// <summary>入れ物がシステムの外へ出た。記録から外す（搬送の途中のものの扱いは、画面の「取り除いた」と同じ）。記録になければ <see cref="HostTakenOutResult.UnknownWork"/>。</summary>
    Task<HostTakenOutResult> ReportTakenOutAsync(ContainerId container, CancellationToken cancellationToken);

    /// <summary>今ある搬送（受けた順）。</summary>
    IReadOnlyList<HostContainerTransportStatus> Transports();

    /// <summary>入れ物の所在（ID の順）。</summary>
    IReadOnlyList<HostContainerLocation> ContainerLocations();

    /// <summary>AGV の一覧（位置と様子。ID の順。ワークの窓口と同じ）。</summary>
    IReadOnlyList<HostAgvStatus> Agvs();

    /// <summary>全体の状態（運転のスタートと停止）。</summary>
    HostSystemStatus SystemStatus();
}

/// <summary>
/// AGV の警報と全体の状態（運転のスタートと停止）を、どの窓口が報告するか（報告の帳面を分け合う窓口のあいだで、同じ報告を重ねないため）。
/// </summary>
public enum HostSystemReporting
{
    /// <summary>この窓口が報告する（ワークの窓口がないとき）。</summary>
    Reports,

    /// <summary>ワークの窓口（搬送の頼みの窓口か、セルとしての窓口）が報告するので、この窓口は報告しない。</summary>
    LeftToWorkLink,
}
