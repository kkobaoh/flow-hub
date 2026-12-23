using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// ワークの中身（段階、レシピ、サイズ、優先度、終わった工程の数、装置の上の加工の段階、レシピの一覧、入庫の指定をするもと）を、だれが持つか。
/// 上位が持つとき（ワークの搬送が上位と連携している：スタンダード・コネクテッド）は、画面へ中身を送らない。このシステムが扱うのは、ID と場所だけ
/// （docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」の 2。内部の記録の持ち方は、変えない）。
/// </summary>
internal enum WorkContentsHolder
{
    /// <summary>このシステムが持つ（インテグレーテッド）。画面へ送る。</summary>
    System,

    /// <summary>上位が持つ（スタンダード・コネクテッド）。画面へ送らない。</summary>
    Host,
}

/// <summary>画面へ送るもとになる、ワークの記録と、指定に使うレシピとサイズ。</summary>
internal sealed record WorksScreenState(IReadOnlyList<WorkRecord> Works, IReadOnlyList<RecipeId> Recipes, IReadOnlyList<WorkSizeId> Sizes)
{
    public static readonly WorksScreenState Empty = new([], [], []);

    /// <summary>ワークの中身を、だれが持つか（上位が持つなら、画面へ中身を送らない）。</summary>
    public WorkContentsHolder WorkContents { get; init; } = WorkContentsHolder.System;

    /// <summary>所在を直すときに選べるローダー（設定のあるもの。シリアルナンバーの順）。</summary>
    public IReadOnlyList<LoaderSerialNumber> Loaders { get; init; } = [];

    /// <summary>所在を直すときに選べる装置（ワークを扱うもの。シリアルナンバーの順）。</summary>
    public IReadOnlyList<DeviceSerialNumber> Devices { get; init; } = [];

    /// <summary>入庫したワークに指定するのはだれか（上位システムなら、画面では指定しない）。</summary>
    public DesignationSource DesignationSource { get; init; } = DesignationSource.Screen;

    /// <summary>
    /// 画面からの入庫の指定を、どう扱うか（画面で指定する、上位が指定するので画面からは指定しない、上位の代わりに画面で指定できる）。
    /// 入庫の指定をするもとと、上位との通信の様子で決まる（docs/domain/host-link.md「画面からの指定と、入庫の指定をするもと」）。
    /// </summary>
    public HostScreenDesignation ScreenDesignation { get; init; } = HostScreenDesignation.OnScreen;

    /// <summary>上位が入庫の前に指定して、覚えている指定（まだ当てていないもの。受けた順）。</summary>
    public IReadOnlyList<HostCellPendingDesignation> PendingDesignations { get; init; } = [];

    public bool Equals(WorksScreenState? other) =>
        other is not null && Works.SequenceEqual(other.Works) && Recipes.SequenceEqual(other.Recipes) && Sizes.SequenceEqual(other.Sizes)
        && Loaders.SequenceEqual(other.Loaders) && Devices.SequenceEqual(other.Devices) && DesignationSource == other.DesignationSource
        && ScreenDesignation == other.ScreenDesignation && WorkContents == other.WorkContents && PendingDesignations.SequenceEqual(other.PendingDesignations);

    public override int GetHashCode() => HashCode.Combine(Works.Count, Recipes.Count, Sizes.Count);
}

/// <summary>画面へ送る、ワークの一覧（「ワーク」の画面）。変わるたびに番号を進める。</summary>
/// <param name="Recipes">指定に使えるレシピの名前（名前の順）。</param>
/// <param name="Sizes">指定に使えるサイズ（名前の順）。</param>
internal sealed record WorksSnapshot(long Version, IReadOnlyList<WorkWire> Works, IReadOnlyList<string> Recipes, IReadOnlyList<string> Sizes)
{
    /// <summary>所在を直すときに選べるローダー。</summary>
    public IReadOnlyList<string> Loaders { get; init; } = [];

    /// <summary>所在を直すときに選べる装置。</summary>
    public IReadOnlyList<string> Devices { get; init; } = [];

    /// <summary>
    /// 入庫したワークに指定するのはだれか（<c>screen</c> か <c>upstream</c>）。ワークの中身を上位が持つので送らないときは <c>heldByHost</c>
    /// （<see cref="ContentsHeldByHost"/>）。
    /// </summary>
    public string DesignationSource { get; init; } = "screen";

    /// <summary>
    /// 画面からの入庫の指定を、どう扱うか。<c>onScreen</c>（画面で指定する）、<c>byHost</c>（上位システムが指定するので、画面からは指定しない。
    /// ワークの中身を上位が持つときも）、<c>standingIn</c>（上位システムが指定する現場だが、上位システムとつながっていない・通信が切れているので、
    /// 上位の代わりに画面で指定できる）。画面は、これで「指定する」を出すかを決める。
    /// </summary>
    public string ScreenDesignation { get; init; } = "onScreen";

    /// <summary>上位が入庫の前に指定して、覚えている指定（まだ当てていないもの。受けた順）。</summary>
    public IReadOnlyList<PendingDesignationWire> PendingDesignations { get; init; } = [];

    /// <summary>
    /// ワークの中身（段階、レシピ、サイズ、優先度、終わった工程の数、装置の上の加工の段階、レシピの一覧、サイズの一覧、入庫の指定をするもと）を、
    /// 上位が持つので、送っていないか。送っていないとき、ワークの stage は <c>heldByHost</c>、装置の上の phase は <c>notTracked</c>（要確認は <c>needsCheck</c> のまま）、
    /// レシピとサイズの一覧は空。
    /// </summary>
    public bool ContentsHeldByHost { get; private init; }

    /// <summary>ワークの中身を上位が持つときの、入庫の指定をするもとの値（送っていない）。</summary>
    internal const string HeldByHost = "heldByHost";

    /// <summary>上位システムが指定するので、画面からは指定しないときの、画面からの入庫の指定の扱いの値。</summary>
    internal const string ByHost = "byHost";

    public static WorksSnapshot From(long version, WorksScreenState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var places = new { Loaders = state.Loaders.Select(l => l.Value).ToArray(), Devices = state.Devices.Select(d => d.Value).ToArray() };
        return state.WorkContents switch
        {
            WorkContentsHolder.System => new WorksSnapshot(version, [.. state.Works.Select(WorkWire.From)], [.. state.Recipes.Select(r => r.Value)], [.. state.Sizes.Select(s => s.Value)])
            {
                Loaders = places.Loaders,
                Devices = places.Devices,
                PendingDesignations = [.. state.PendingDesignations.Select(PendingDesignationWire.From)],
                DesignationSource = ConfigurationSnapshot.SourceText(state.DesignationSource),
                ScreenDesignation = state.ScreenDesignation switch
                {
                    HostScreenDesignation.OnScreen => "onScreen",
                    HostScreenDesignation.ByHost => ByHost,
                    HostScreenDesignation.StandingIn => "standingIn",
                    var unknown => throw new InvalidOperationException($"知らない、画面からの指定の扱いです（{unknown}）。"),
                },
            },

            // 上位が持つ：ID と場所だけを送る（レシピとサイズの一覧、入庫の指定をするもとも、送らない）
            WorkContentsHolder.Host => new WorksSnapshot(version, [.. state.Works.Select(w => WorkWire.From(w).WithoutContents())], [], [])
            {
                Loaders = places.Loaders,
                Devices = places.Devices,
                DesignationSource = HeldByHost,
                ScreenDesignation = ByHost,
                ContentsHeldByHost = true,
            },
            _ => throw new InvalidOperationException($"知らない、ワークの中身を持つ相手です（{state.WorkContents}）。"),
        };
    }

    public bool Equals(WorksSnapshot? other) =>
        other is not null && Version == other.Version && Works.SequenceEqual(other.Works) && Recipes.SequenceEqual(other.Recipes) && Sizes.SequenceEqual(other.Sizes)
        && Loaders.SequenceEqual(other.Loaders) && Devices.SequenceEqual(other.Devices) && DesignationSource == other.DesignationSource
        && ScreenDesignation == other.ScreenDesignation && ContentsHeldByHost == other.ContentsHeldByHost && PendingDesignations.SequenceEqual(other.PendingDesignations);

    public override int GetHashCode() => HashCode.Combine(Version, Works.Count);
}

/// <summary>画面へ送る、上位が入庫の前に指定して覚えている指定1つ。優先度は順位（順位なしは null）。</summary>
internal sealed record PendingDesignationWire(string Work, string Recipe, string Size, int? Priority, DateTimeOffset ReceivedAt)
{
    public static PendingDesignationWire From(HostCellPendingDesignation pending)
    {
        ArgumentNullException.ThrowIfNull(pending);
        return new(pending.Work.Value, pending.Recipe.Value, pending.Size.Value, WorkWire.RankOf(pending.Priority), pending.ReceivedAt);
    }
}

/// <summary>
/// ワークの所在。kind は <c>loader</c>（loader は、そのローダー）、<c>device</c>（device は、その装置。phase は <c>processing</c>、<c>finished</c>、<c>needsCheck</c>）、
/// <c>agv</c>（transport は、積んだ搬送の番号）、<c>unknown</c>（所在不明。reason は <c>idMismatch</c>、<c>transferInterrupted</c>、<c>restartedOnAgv</c>）。
/// ワークの中身を上位が持つときは、装置の上の phase を <c>notTracked</c>（加工の段階は、このシステムが追っていない。場所だけ）にする。要確認は <c>needsCheck</c> のまま。
/// </summary>
internal sealed record WorkLocationWire(string Kind, string? Loader, string? Device = null, string? Phase = null, long? Transport = null, string? Reason = null)
{
    /// <summary>装置の上の加工の段階を、このシステムが追っていないときの値。</summary>
    internal const string PhaseNotTracked = "notTracked";

    /// <summary>
    /// 装置の上の加工の段階（加工中、加工が終わった）を送らない形にする（場所だけ）。要確認は、人が確かめるものなので、そのまま送る。装置の上でなければ、変えない。
    /// </summary>
    public WorkLocationWire WithoutProcessingPhase() => Phase is "processing" or "finished" ? this with { Phase = PhaseNotTracked } : this;
}

/// <summary>
/// ワークの入庫のもと。kind は <c>loader</c>（入庫したローダー）か <c>device</c>（上位が、その上にあると知らせた装置）。serialNumber は、そのシリアルナンバー。
/// </summary>
internal sealed record WorkEntrySourceWire(string Kind, string SerialNumber)
{
    public static WorkEntrySourceWire From(WorkEntrySource source) => source switch
    {
        EnteredAtLoader { SerialNumber: var loader } => new("loader", loader.Value),
        ReportedOnDevice { SerialNumber: var device } => new("device", device.Value),
        _ => throw new InvalidOperationException($"知らない、入庫のもとです（{source}）。"),
    };
}

/// <summary>
/// 画面へ送る、ワーク1個。stage は <c>awaiting</c>（指定を待っている）か <c>designated</c>。指定を待っているあいだは、レシピ・サイズ・優先度が null。
/// 優先度は順位（順位なしは null）。ワークの中身を上位が持つときは、stage が <c>heldByHost</c> で、レシピ・サイズ・優先度・工程の数を送らない
/// （<see cref="WithoutContents"/>）。
/// </summary>
internal sealed record WorkWire(
    string Id,
    bool Temporary,
    WorkLocationWire Location,
    string Form,
    WorkEntrySourceWire EntrySource,
    string Stage,
    string? Recipe,
    string? Size,
    int? Priority,
    int CompletedSteps,
    int TotalSteps,
    DateTimeOffset EnteredAt,
    DateTimeOffset WaitingSince)
{
    /// <summary>ワークの中身を上位が持つときの、stage の値（段階を送っていない）。</summary>
    internal const string StageHeldByHost = "heldByHost";

    /// <summary>
    /// ワークの中身（段階、レシピ、サイズ、優先度、工程の数、装置の上の加工の段階）を送らない形にする（上位が持つ。扱うのは、ID と場所だけ）。
    /// ID、仮の ID か、所在（要確認は、そのまま）、形、入庫のもと、時刻は、送る。
    /// </summary>
    public WorkWire WithoutContents() => this with
    {
        Location = Location.WithoutProcessingPhase(),
        Stage = StageHeldByHost,
        Recipe = null,
        Size = null,
        Priority = null,
        CompletedSteps = 0,
        TotalSteps = 0,
    };

    /// <summary>優先度の順位（1 以上）。順位なしは null。</summary>
    internal static int? RankOf(WorkPriority priority) => priority switch
    {
        RankedPriority { Order: var order } => order,
        UnrankedPriority => null,
        _ => throw new InvalidOperationException($"知らない優先度です（{priority}）。"),
    };

    public static WorkWire From(WorkRecord work)
    {
        ArgumentNullException.ThrowIfNull(work);
        var location = work.Location switch
        {
            OnLoader { Loader: var loader } => new WorkLocationWire("loader", loader.Value),
            OnDevice { Device: var device, Phase: var phase } => new WorkLocationWire("device", null, device.Value, phase switch
            {
                DeviceWorkPhase.Processing => "processing",
                DeviceWorkPhase.Finished => "finished",
                DeviceWorkPhase.NeedsCheck => "needsCheck",
                _ => throw new InvalidOperationException($"知らない、装置の上の段階です（{phase}）。"),
            }),
            InAgv { LoadedBy: var transport } => new WorkLocationWire("agv", null, Transport: transport.Value),
            WorkLocationUnknown { Reason: var reason } => new WorkLocationWire("unknown", null, Reason: reason switch
            {
                WorkLostReason.IdMismatch => "idMismatch",
                WorkLostReason.TransferInterrupted => "transferInterrupted",
                WorkLostReason.RestartedOnAgv => "restartedOnAgv",
                _ => throw new InvalidOperationException($"知らない、所在不明のわけです（{reason}）。"),
            }),
            _ => throw new InvalidOperationException($"知らないワークの所在です（{work.Location}）。"),
        };
        var basic = new WorkWire(
            work.Id.Value,
            work.Origin == WorkIdOrigin.Temporary,
            location,
            WorkSettingsEndpoints.FormText(work.Form),
            WorkEntrySourceWire.From(work.EntrySource),
            "awaiting",
            null,
            null,
            null,
            0,
            0,
            work.EnteredAt,
            work.WaitingSince);
        return work.Stage switch
        {
            AwaitingDesignation => basic,
            WorkDesignated d => basic with
            {
                Stage = "designated",
                Recipe = d.Recipe.Id.Value,
                Size = d.Size.Value,
                Priority = RankOf(d.Priority),
                CompletedSteps = d.CompletedSteps,
                TotalSteps = d.Recipe.Steps.Count,
            },
            _ => throw new InvalidOperationException($"知らないワークの進み具合です（{work.Stage}）。"),
        };
    }
}
