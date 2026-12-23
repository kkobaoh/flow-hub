using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Contracts;

// セルとしての窓口（docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）。
// インテグレーテッドは、このシステムを製造セル（1台の大きな装置）に見立てる。セルの中（搬送、加工装置とのやり取り）はこのシステムが回し、
// 上位は「何を作るか」（ワークごとのレシピ・サイズ・優先度）だけを言う。搬送の頼みの窓口（IHostWorkLink。スタンダード・コネクテッド）とは、別の窓口。

/// <summary>上位からの、入庫の指定（ワークごとのレシピ・サイズ・優先度。人が画面でする「入庫の指定」と同じ中身）。</summary>
/// <param name="Command">コマンド ID（同じ ID の指定がもう一度届いたら、前の答えを返す）。</param>
/// <param name="Work">ワークの ID（まだ入庫していない ID でもよい。覚えておき、入庫したら当てる）。</param>
/// <param name="Recipe">レシピの名前（レシピそのものは、このシステムの画面で登録しておく）。</param>
/// <param name="Size">サイズ（登録してあるサイズ）。</param>
/// <param name="Priority">優先度（省いたら、順位なし）。</param>
public sealed record HostDesignationRequest(HostCommandId Command, WorkId Work, RecipeId Recipe, WorkSizeId Size, WorkPriority Priority);

/// <summary>入庫の指定への答え。</summary>
public abstract record HostDesignationAnswer
{
    private protected HostDesignationAnswer()
    {
    }
}

/// <summary>受けた。</summary>
/// <param name="State">その場で当てたか、入庫を待って覚えたか。</param>
public sealed record HostDesignationAccepted(HostDesignationState State) : HostDesignationAnswer;

/// <summary>断った（断った指定は、覚えない。原因を直してから、同じコマンド ID で指定し直せる）。</summary>
public sealed record HostDesignationRefused(HostDesignationRefusal Reason) : HostDesignationAnswer;

/// <summary>受けた指定を、どうしたか。</summary>
public enum HostDesignationState
{
    /// <summary>入庫しているワークに、その場で当てた。</summary>
    Designated,

    /// <summary>まだ入庫していない ID なので、覚えた（入庫したら当てる）。</summary>
    AwaitingEntry,
}

/// <summary>
/// 入庫の指定を断るわけ（画面の指定の断りと同じ確かめを、通信の言葉にしたもの）。読めない指定と、上位とつないでいない（セルとしての窓口がない）ことは、
/// 通信の形の側（外部との窓口）が、搬送の頼みの窓口と同じ言葉（<see cref="HostRequestRefusal.Unreadable"/>・<see cref="HostRequestRefusal.NotLinked"/>）で断る。
/// </summary>
public enum HostDesignationRefusal
{
    /// <summary>同じコマンド ID で、中身が違う。</summary>
    CommandIdReused,

    /// <summary>この現場では、画面で指定する（入庫の指定をするもとが「画面」）。</summary>
    DesignatedOnScreen,

    /// <summary>知らないレシピ。</summary>
    RecipeNotFound,

    /// <summary>知らないサイズ。</summary>
    SizeNotFound,

    /// <summary>もう指定してある（指定の済んだワーク。入庫の前に覚えた、ほかのコマンド ID の指定がもうあるワークも）。</summary>
    AlreadyDesignated,

    /// <summary>レシピの最初の工程の装置が受け取る形が、ワークの形と合わない。</summary>
    InputFormMismatch,

    /// <summary>レシピの最後の工程の装置が出す形が、入庫したローダーの出庫する形と合わない。</summary>
    OutputFormMismatch,

    /// <summary>入庫のもとがローダーでない（上位が、装置の上にあると知らせたワーク）。出庫先が決まらない。</summary>
    EntrySourceNotLoader,

    /// <summary>仮の ID のワーク（ID を読めなかった、同じ ID があった）。上位からは指定しない（人が ID を直してから指定する。2026-12-16）。</summary>
    TemporaryWorkId,
}

/// <summary>指定の取り消しの結果。</summary>
public enum HostDesignationCancelResult
{
    /// <summary>取り消した（入庫の前に覚えた指定は捨て、入庫しているワークは「指定を待っている」に戻した）。</summary>
    Canceled,

    /// <summary>取り消す指定がない（知らないワークで、覚えた指定もない。まだ指定を待っている）。</summary>
    NotDesignated,

    /// <summary>もう運び始めたので、取り消さない。</summary>
    AlreadyMoving,

    /// <summary>この現場では、画面で指定する（入庫の指定をするもとが「画面」）。上位からは、取り消さない。</summary>
    DesignatedOnScreen,
}

/// <summary>優先度の変更の結果（画面の操作と同じ決まり）。</summary>
public enum HostPriorityChangeResult
{
    Saved,

    /// <summary>そのワークがない。</summary>
    WorkNotFound,

    /// <summary>まだ指定を待っている（優先度は、指定のあとで変える）。</summary>
    NotDesignated,
}

/// <summary>運転状態と、止めたのはだれか（運転状態と一緒に持つ。DB には残さない）。</summary>
public enum HostOperationHold
{
    /// <summary>スタートしている。</summary>
    Running,

    /// <summary>人が止めた（画面で停止にした。起動のときの停止も）。上位からは、スタートできない。</summary>
    StoppedByPerson,

    /// <summary>上位が止めた。上位からも画面からも、スタートできる。</summary>
    StoppedByHost,
}

/// <summary>運転のスタートの頼みの結果。</summary>
public enum HostStartResult
{
    /// <summary>スタートにした（もうスタートなら、そのまま）。</summary>
    Accepted,

    /// <summary>人が画面で止めたので、上位からはスタートできない。</summary>
    StoppedByPerson,

    /// <summary>マップを公開している途中。</summary>
    MapPublishing,

    /// <summary>公開中のマップが、今の決まりに合わない（公開し直してから）。</summary>
    MapNeedsRepublish,

    /// <summary>マップが、まだ公開されていない。</summary>
    MapNotPublished,
}

/// <summary>
/// 運転状態を切り替えるポート（上位からのスタートと停止のため。実装は、組み立てが、配車の運転状態の窓口につなぐ）。
/// </summary>
public interface IHostOperationSwitch
{
    /// <summary>運転状態がスタートか。</summary>
    bool IsRunning { get; }

    /// <summary>スタートにする（画面のスタートと同じ確かめを通る）。<see cref="HostStartResult.StoppedByPerson"/> は返さない。</summary>
    Task<HostStartResult> StartAsync(CancellationToken cancellationToken);

    /// <summary>停止にする。</summary>
    Task StopAsync(CancellationToken cancellationToken);
}

/// <summary>上位との通信の様子（画面から指定できるかの判断に使う）。</summary>
public enum HostCellConnection
{
    /// <summary>上位とつながない設定（スタンドアロン）。</summary>
    NoHost,

    /// <summary>上位とつないでいて、報告が届いている。</summary>
    Connected,

    /// <summary>上位とつないでいて、通信が切れている。</summary>
    Disconnected,

    /// <summary>上位とつないでいて、起動してから、まだ届いたかがわからない（最初の報告か確かめの結果を待っている）。</summary>
    Unconfirmed,
}

/// <summary>画面からの入庫の指定を、どう扱うか。</summary>
public enum HostScreenDesignation
{
    /// <summary>画面で指定する（入庫の指定をするもとが「画面」）。</summary>
    OnScreen,

    /// <summary>上位が指定する（画面からは指定しない）。</summary>
    ByHost,

    /// <summary>
    /// 上位が指定する現場だが、上位の代わりに、画面で指定できる（上位との通信が切れているあいだ。上位とつながない設定で、もとが「上位」になっているとき）。
    /// </summary>
    StandingIn,
}

/// <summary>
/// 画面からの入庫の指定を受けるかの判断（副作用のない計算。docs/domain/host-link.md「画面からの指定と、入庫の指定をするもと」）。
/// </summary>
public static class HostScreenDesignationRules
{
    /// <summary>
    /// 入庫の指定をするもとが「画面」なら、画面で指定する。「上位」なら、上位とつながっているあいだ（起動してすぐの、まだわからないあいだも）は画面から指定せず、
    /// 上位との通信が切れているあいだと、上位とつながない設定のときは、上位の代わりに画面で指定できる（上位がなくても生産できる）。
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値のとき。</exception>
    public static HostScreenDesignation Decide(DesignationSource source, HostCellConnection connection) => (source, connection) switch
    {
        (DesignationSource.Screen, HostCellConnection.NoHost or HostCellConnection.Connected or HostCellConnection.Disconnected or HostCellConnection.Unconfirmed) => HostScreenDesignation.OnScreen,

        // 起動してすぐの、まだわからないあいだは、切れているとみなさない（上位が指定するかもしれないので、画面で指定できるようにしない）
        (DesignationSource.Upstream, HostCellConnection.Connected or HostCellConnection.Unconfirmed) => HostScreenDesignation.ByHost,
        (DesignationSource.Upstream, HostCellConnection.NoHost or HostCellConnection.Disconnected) => HostScreenDesignation.StandingIn,
        _ => throw new ArgumentOutOfRangeException(nameof(source), (source, connection), "決めていない値の、入庫の指定をするもとか、上位との通信の様子です。"),
    };
}

// ---- 上位への報告（セルとして） ----

/// <summary>入庫した（ワークの ID、ローダー、指定を待っているか・指定済みか）。</summary>
public sealed record HostWorkEnteredReport(WorkId Work, LoaderSerialNumber Loader, HostEntryDesignation Designation) : HostReportContent;

/// <summary>入庫したワークの、指定の様子。</summary>
public enum HostEntryDesignation
{
    /// <summary>指定を待っている。</summary>
    AwaitingDesignation,

    /// <summary>指定済み（入庫の前に覚えた指定を当てた）。</summary>
    Designated,
}

/// <summary>指定を受けた（ワークに、レシピ・サイズ・優先度を当てた）。</summary>
/// <param name="By">だれが指定したか（上位か、画面か）。</param>
public sealed record HostWorkDesignatedReport(WorkId Work, RecipeId Recipe, HostDesignator By) : HostReportContent;

/// <summary>指定したのは、だれか。</summary>
public enum HostDesignator
{
    /// <summary>上位。</summary>
    Host,

    /// <summary>画面（人）。</summary>
    Screen,
}

/// <summary>指定を断った：入庫の前に覚えた指定を、入庫したときに当てられなかった（ワークは、指定を待っている）。</summary>
public sealed record HostDesignationRefusedReport(HostCommandId Command, WorkId Work, HostDesignationRefusal Reason) : HostReportContent;

/// <summary>工程の進み具合：何番めの工程が、どの装置で、始まった・終わった。</summary>
public sealed record HostProcessStepReport : HostReportContent
{
    /// <param name="step">何番めの工程か（1 から）。</param>
    /// <exception cref="ArgumentOutOfRangeException">工程の番号が 1 未満のとき。</exception>
    public HostProcessStepReport(WorkId work, int step, DeviceSerialNumber device, HostStepState state)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentOutOfRangeException.ThrowIfLessThan(step, 1);
        Work = work;
        Step = step;
        Device = device;
        State = state;
    }

    public WorkId Work { get; }

    public int Step { get; }

    public DeviceSerialNumber Device { get; }

    public HostStepState State { get; }
}

/// <summary>工程の様子。</summary>
public enum HostStepState
{
    /// <summary>始まった（AGV が、装置に降ろし終えた）。</summary>
    Started,

    /// <summary>終わった（装置が「加工が終わった」と知らせた）。</summary>
    Finished,
}

/// <summary>出庫できる：すべての工程が終わって、入庫したローダーへ戻した。</summary>
public sealed record HostWorkReadyToExitReport(WorkId Work, LoaderSerialNumber Loader) : HostReportContent;

/// <summary>取り出された：ローダーから取り出された・人が画面で取り除いた（システムの外へ出た）。</summary>
public sealed record HostWorkTakenOutReport(WorkId Work) : HostReportContent;

/// <summary>
/// セルの中の搬送の様子（積んだ、降ろした、終わった、中断した、取りやめた）。スタンダードの「搬送の進み具合」と同じ言葉で、
/// コマンド ID の代わりに、このシステムの搬送の番号と、ワークの ID を添える。
/// </summary>
public sealed record HostCellTransportReport : HostReportContent
{
    /// <param name="transport">このシステムの搬送の番号（1 以上）。</param>
    /// <exception cref="ArgumentOutOfRangeException">搬送の番号が 1 未満、または、セルの中の搬送で報告しない進み具合のとき。</exception>
    public HostCellTransportReport(long transport, WorkId work, HostTransportProgress progress)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentOutOfRangeException.ThrowIfLessThan(transport, 1);
        if (progress is not (HostTransportProgress.Loaded or HostTransportProgress.Unloaded or HostTransportProgress.Completed or HostTransportProgress.Interrupted or HostTransportProgress.Canceled))
        {
            throw new ArgumentOutOfRangeException(nameof(progress), progress, "セルの中の搬送で報告するのは、積んだ・降ろした・終わった・中断した・取りやめた、だけです。");
        }

        Transport = transport;
        Work = work;
        Progress = progress;
    }

    public long Transport { get; }

    public WorkId Work { get; }

    public HostTransportProgress Progress { get; }
}

// ---- 問い合わせ（セルとして） ----

/// <summary>ワークの様子（問い合わせの答え）。</summary>
public enum HostCellWorkState
{
    /// <summary>入庫して、指定を待っている。</summary>
    AwaitingDesignation,

    /// <summary>ローダーの上で、最初の工程へ運ばれるのを待っている。</summary>
    WaitingForTransport,

    /// <summary>AGV が運んでいる。</summary>
    InTransport,

    /// <summary>装置の上で、加工している。</summary>
    Processing,

    /// <summary>装置の上で、加工が終わって、取りに来るのを待っている。</summary>
    ProcessingFinished,

    /// <summary>装置の上で、要確認（加工のリクエストを断られたか、返事がなかった）。</summary>
    NeedsCheck,

    /// <summary>すべての工程が終わって、ローダーへ戻した（取り出されるのを待っている）。</summary>
    ReadyToExit,

    /// <summary>所在不明。</summary>
    Lost,
}

/// <summary>ワークの、指定とレシピの進み具合。</summary>
public abstract record HostCellRecipeProgress
{
    private protected HostCellRecipeProgress()
    {
    }

    /// <summary>まだ指定していない。</summary>
    public static HostCellRecipeProgress NotDesignated { get; } = new HostCellNotDesignated();
}

/// <summary>まだ指定していない。</summary>
public sealed record HostCellNotDesignated : HostCellRecipeProgress
{
    internal HostCellNotDesignated()
    {
    }
}

/// <summary>指定済み。</summary>
/// <param name="CompletedSteps">終わった工程の数。</param>
/// <param name="TotalSteps">レシピの工程の数。</param>
public sealed record HostCellDesignated(RecipeId Recipe, WorkSizeId Size, WorkPriority Priority, int CompletedSteps, int TotalSteps) : HostCellRecipeProgress;

/// <summary>ワークの一覧の1個ぶん（所在と進み具合）。</summary>
public sealed record HostCellWork(WorkId Work, HostPlace Place, HostCellWorkState State, HostCellRecipeProgress Recipe);

/// <summary>入庫の前に覚えた指定（まだ当てていないもの）。</summary>
public sealed record HostCellPendingDesignation(HostCommandId Command, WorkId Work, RecipeId Recipe, WorkSizeId Size, WorkPriority Priority, DateTimeOffset ReceivedAt);

/// <summary>装置の様子の1台ぶん（ワークの設定のある装置）。</summary>
/// <param name="Accepting">まだ使っていない「受け入れできる」の知らせがあるか。</param>
/// <param name="Works">装置の上のワーク（ID の順）。</param>
public sealed record HostCellDevice(DeviceSerialNumber Device, bool Accepting, IReadOnlyList<WorkId> Works);

/// <summary>全体の状態（運転状態と、止めたのはだれか）。</summary>
public sealed record HostCellStatus(HostOperationHold Hold);

/// <summary>
/// セルとしての窓口（上位とつなぐインテグレーテッド）。上位からの入庫の指定、指定の取り消し、優先度の変更、運転のスタートと停止、問い合わせを受ける。
/// 通信の形（JSON、HTTP）は、外部との窓口（Gateway）が受け持つ。
/// </summary>
public interface IHostCellLink
{
    /// <summary>入庫の指定を受けるか、断る。入庫しているワークには、その場で当てる。まだ入庫していない ID なら、覚えて、入庫したら当てる。</summary>
    Task<HostDesignationAnswer> DesignateAsync(HostDesignationRequest request, CancellationToken cancellationToken);

    /// <summary>まだ運び始めていないワークの指定か、入庫の前に覚えた指定を取り消す。</summary>
    Task<HostDesignationCancelResult> CancelDesignationAsync(WorkId work, CancellationToken cancellationToken);

    /// <summary>指定の済んだワークの優先度を変える。</summary>
    Task<HostPriorityChangeResult> ChangePriorityAsync(WorkId work, WorkPriority priority, CancellationToken cancellationToken);

    /// <summary>運転をスタートにする。人が画面で止めたものは、断る。</summary>
    Task<HostStartResult> StartOperationAsync(CancellationToken cancellationToken);

    /// <summary>運転を停止にする（いつでもできる）。</summary>
    Task StopOperationAsync(CancellationToken cancellationToken);

    /// <summary>ワークの一覧（所在と進み具合。ID の順）。</summary>
    IReadOnlyList<HostCellWork> Works();

    /// <summary>入庫の前に覚えた指定（まだ当てていないもの。受けた順）。</summary>
    IReadOnlyList<HostCellPendingDesignation> PendingDesignations();

    /// <summary>装置の様子（シリアルナンバーの順）。</summary>
    IReadOnlyList<HostCellDevice> Devices();

    /// <summary>AGV の一覧（搬送の頼みの窓口と同じ形）。</summary>
    IReadOnlyList<HostAgvStatus> Agvs();

    /// <summary>全体の状態。</summary>
    HostCellStatus Status();
}

/// <summary>セルとしての窓口が、判断をした（組み立てが、わけをログに残す）。</summary>
/// <param name="Kind">何の判断か。</param>
/// <param name="Subject">何についてか（ワークの ID、コマンド ID など。人が読む文）。</param>
/// <param name="Why">判断と、そのわけ（人が読む文）。</param>
public sealed record HostCellDecided(EventMetadata Metadata, HostCellDecisionKind Kind, string Subject, string Why) : IIntegrationEvent;

/// <summary>セルとしての窓口の判断の種類。</summary>
public enum HostCellDecisionKind
{
    /// <summary>上位からの入庫の指定を、受けるか断るか。</summary>
    Designation,

    /// <summary>入庫の前に覚えた指定を、入庫したワークに当てるか。</summary>
    DesignationAtEntry,

    /// <summary>画面からの入庫の指定を、受けるか断るか。</summary>
    ScreenDesignation,

    /// <summary>指定の取り消しを、受けるか断るか。</summary>
    DesignationCancel,

    /// <summary>上位からの運転のスタートを、受けるか断るか。</summary>
    OperationStart,

    /// <summary>運転を停止にした（だれが止めたか）。</summary>
    OperationStop,
}
