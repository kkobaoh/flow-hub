using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>画面へ送るもとになる、ワークの記録と、指定に使うレシピとサイズ。</summary>
internal sealed record WorksScreenState(IReadOnlyList<WorkRecord> Works, IReadOnlyList<RecipeId> Recipes, IReadOnlyList<WorkSizeId> Sizes)
{
    public static readonly WorksScreenState Empty = new([], [], []);

    /// <summary>所在を直すときに選べるローダー（設定のあるもの。シリアルナンバーの順）。</summary>
    public IReadOnlyList<LoaderSerialNumber> Loaders { get; init; } = [];

    /// <summary>所在を直すときに選べる装置（ワークを扱うもの。シリアルナンバーの順）。</summary>
    public IReadOnlyList<DeviceSerialNumber> Devices { get; init; } = [];

    /// <summary>入庫したワークに指定するのはだれか（上位システムなら、画面では指定しない）。</summary>
    public DesignationSource DesignationSource { get; init; } = DesignationSource.Screen;

    public bool Equals(WorksScreenState? other) =>
        other is not null && Works.SequenceEqual(other.Works) && Recipes.SequenceEqual(other.Recipes) && Sizes.SequenceEqual(other.Sizes)
        && Loaders.SequenceEqual(other.Loaders) && Devices.SequenceEqual(other.Devices) && DesignationSource == other.DesignationSource;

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

    /// <summary>入庫したワークに指定するのはだれか（<c>screen</c> か <c>upstream</c>）。</summary>
    public string DesignationSource { get; init; } = "screen";

    public static WorksSnapshot From(long version, WorksScreenState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new WorksSnapshot(version, [.. state.Works.Select(WorkWire.From)], [.. state.Recipes.Select(r => r.Value)], [.. state.Sizes.Select(s => s.Value)])
        {
            Loaders = [.. state.Loaders.Select(l => l.Value)],
            Devices = [.. state.Devices.Select(d => d.Value)],
            DesignationSource = ConfigurationSnapshot.SourceText(state.DesignationSource),
        };
    }

    public bool Equals(WorksSnapshot? other) =>
        other is not null && Version == other.Version && Works.SequenceEqual(other.Works) && Recipes.SequenceEqual(other.Recipes) && Sizes.SequenceEqual(other.Sizes)
        && Loaders.SequenceEqual(other.Loaders) && Devices.SequenceEqual(other.Devices) && DesignationSource == other.DesignationSource;

    public override int GetHashCode() => HashCode.Combine(Version, Works.Count);
}

/// <summary>
/// ワークの所在。kind は <c>loader</c>（loader は、そのローダー）、<c>device</c>（device は、その装置。phase は <c>processing</c>、<c>finished</c>、<c>needsCheck</c>）、
/// <c>agv</c>（transport は、積んだ搬送の番号）、<c>unknown</c>（所在不明。reason は <c>idMismatch</c>、<c>transferInterrupted</c>、<c>restartedOnAgv</c>）。
/// </summary>
internal sealed record WorkLocationWire(string Kind, string? Loader, string? Device = null, string? Phase = null, long? Transport = null, string? Reason = null);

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
/// 優先度は順位（順位なしは null）。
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
                Priority = d.Priority switch
                {
                    RankedPriority { Order: var order } => order,
                    UnrankedPriority => null,
                    _ => throw new InvalidOperationException($"知らない優先度です（{d.Priority}）。"),
                },
                CompletedSteps = d.CompletedSteps,
                TotalSteps = d.Recipe.Steps.Count,
            },
            _ => throw new InvalidOperationException($"知らないワークの進み具合です（{work.Stage}）。"),
        };
    }
}
