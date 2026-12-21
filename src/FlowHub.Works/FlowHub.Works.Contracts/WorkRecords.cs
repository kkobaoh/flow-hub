using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Works.Contracts;

/// <summary>ワークの ID（ワークを、1個ずつこれで見分ける）。前後の空白は落とす。</summary>
public sealed record WorkId
{
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public WorkId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value.Trim();
    }

    public string Value { get; }

    /// <summary>仮の ID の頭。このシステムが付ける仮の ID だけが使う（docs/domain/works.md「ローダーと入出庫」）。</summary>
    public const string TemporaryPrefix = "TMP-";

    /// <summary>
    /// 仮の ID の頭（<see cref="TemporaryPrefix"/>。大文字と小文字は区別しない）で始まるか。人や相手が入れても、仮の ID と見分けがつかなくなるので、
    /// 読めなかったのと同じに扱う（2026-12-17 に推奨で決定）。
    /// </summary>
    public bool HasTemporaryPrefix => Value.StartsWith(TemporaryPrefix, StringComparison.OrdinalIgnoreCase);

    public override string ToString() => Value;
}

/// <summary>
/// ワークの変わらない内部の番号（1 から、入庫した順に付ける）。ID（<see cref="WorkId"/>）は仮の ID から本当の ID に直ることがあるので、
/// 配車への頼み（運ぶものの参照）、ワークの搬送計画、受け渡しは、この番号でワークを覚える（docs/domain/works.md「ローダーと入出庫」）。
/// </summary>
public sealed record WorkNumber
{
    /// <exception cref="ArgumentOutOfRangeException">1 未満のとき。</exception>
    public WorkNumber(long value)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
        Value = value;
    }

    public long Value { get; }

    /// <summary>配車への頼みの、運ぶものの参照（番号を 10 進の文字にしたもの。配車にとっては中身のわからない文字）。</summary>
    public string CargoRef => Value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>運ぶものの参照（<see cref="CargoRef"/>）から、番号を読む。読めなければ false。</summary>
    public static bool TryParseCargoRef(string cargoRef, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out WorkNumber? number)
    {
        ArgumentNullException.ThrowIfNull(cargoRef);
        if (long.TryParse(cargoRef, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) && value >= 1)
        {
            number = new WorkNumber(value);
            return true;
        }

        number = null;
        return false;
    }

    public override string ToString() => CargoRef;
}

/// <summary>ローダーが読んだワークの ID（読めなかったときも）。</summary>
public abstract record ReadWorkId
{
    private protected ReadWorkId()
    {
    }

    /// <summary>読めなかった。</summary>
    public static ReadWorkId Unreadable { get; } = new WorkIdUnreadable();

    /// <summary>読んだ ID。仮の ID の頭で始まる ID は、読めなかったのと同じに扱う（仮の ID と見分けがつかなくなるため）。</summary>
    public static ReadWorkId Of(WorkId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return id.HasTemporaryPrefix ? Unreadable : new WorkIdRead(id);
    }
}

/// <summary>読めた。</summary>
public sealed record WorkIdRead : ReadWorkId
{
    internal WorkIdRead(WorkId id)
    {
        Id = id;
    }

    public WorkId Id { get; }
}

/// <summary>読めなかった。</summary>
public sealed record WorkIdUnreadable : ReadWorkId
{
    internal WorkIdUnreadable()
    {
    }
}

/// <summary>ワークの優先度（生産を止めないための順位。1 が一番先）。入れなければ順位なし（順位のあるものの後ろ）。</summary>
public abstract record WorkPriority
{
    private protected WorkPriority()
    {
    }

    /// <summary>順位なし。</summary>
    public static WorkPriority None { get; } = new UnrankedPriority();

    /// <exception cref="ArgumentOutOfRangeException">1 未満のとき。</exception>
    public static WorkPriority Rank(int rank) => new RankedPriority(rank);
}

/// <summary>順位がある（1 以上）。</summary>
public sealed record RankedPriority : WorkPriority
{
    internal RankedPriority(int rank)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(rank, 1);
        Order = rank;
    }

    /// <summary>順位（1 以上。1 が一番先）。</summary>
    public int Order { get; }
}

/// <summary>順位なし。</summary>
public sealed record UnrankedPriority : WorkPriority
{
    internal UnrankedPriority()
    {
    }
}

/// <summary>ワークの所在。</summary>
public abstract record WorkLocation
{
    private protected WorkLocation()
    {
    }
}

/// <summary>ローダーの上。</summary>
public sealed record OnLoader(LoaderSerialNumber Loader) : WorkLocation;

/// <summary>装置の上（届け終えたあと、運び出すまで）。</summary>
public sealed record OnDevice(DeviceSerialNumber Device, DeviceWorkPhase Phase) : WorkLocation;

/// <summary>AGV の中（その搬送で積んだ。届け終えるまで）。</summary>
public sealed record InAgv(TransportId LoadedBy) : WorkLocation;

/// <summary>所在がわからない（運ばない。人が確かめて直すか、取り除く。基本の原則2）。</summary>
public sealed record WorkLocationUnknown(WorkLostReason Reason) : WorkLocation;

/// <summary>所在がわからなくなったわけ。</summary>
public enum WorkLostReason
{
    /// <summary>受け渡しの完了で届いたワークの ID が、約束と違った。</summary>
    IdMismatch,

    /// <summary>受け渡しの途中で、搬送を取りやめた（どこまで受け渡したかわからない）。</summary>
    TransferInterrupted,

    /// <summary>AGV の中にあったまま、再起動した（積んだ搬送が残らない）。</summary>
    RestartedOnAgv,
}

/// <summary>装置の上のワークの段階。</summary>
public enum DeviceWorkPhase
{
    /// <summary>加工している（届け終えたあと、「加工が終わった」が届くまで）。</summary>
    Processing,

    /// <summary>加工が終わった（取りに来るのを待っている）。</summary>
    Finished,

    /// <summary>加工のリクエストを断られたか、返事がなかった（要確認。自動で出し直さない。人が確かめる）。</summary>
    NeedsCheck,
}

/// <summary>ワークを受け入れる相手（装置か、出庫するローダー）。</summary>
public abstract record WorkAcceptor
{
    private protected WorkAcceptor()
    {
    }

    public static WorkAcceptor Device(DeviceSerialNumber device) => new DeviceAcceptor(device);

    public static WorkAcceptor Loader(LoaderSerialNumber loader) => new LoaderAcceptor(loader);
}

/// <summary>装置（「受け入れできる」）。</summary>
public sealed record DeviceAcceptor : WorkAcceptor
{
    internal DeviceAcceptor(DeviceSerialNumber device)
    {
        ArgumentNullException.ThrowIfNull(device);
        SerialNumber = device;
    }

    public DeviceSerialNumber SerialNumber { get; }
}

/// <summary>ローダー（「出庫を受け入れできる」）。</summary>
public sealed record LoaderAcceptor : WorkAcceptor
{
    internal LoaderAcceptor(LoaderSerialNumber loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        SerialNumber = loader;
    }

    public LoaderSerialNumber SerialNumber { get; }
}

/// <summary>
/// まだ使っていない「受け入れできる」の知らせ（知らせ1回で、ワークを1個運ぶ）。相手ごとに1つまで。
/// </summary>
/// <param name="Since">知らせを受けた時刻（重なって届いても変えない）。</param>
public sealed record AcceptanceSignal(WorkAcceptor Acceptor, DateTimeOffset Since);

/// <summary>「受け入れできる」の知らせを受けた結果。</summary>
public enum SignalResult
{
    /// <summary>覚えた。</summary>
    Recorded,

    /// <summary>まだ使っていない同じ知らせがあるので、1回とみなした（時刻も変えない）。</summary>
    AlreadyRecorded,

    /// <summary>ワークの設定のない装置か、登録にない・設定のないローダーなので、覚えなかった。</summary>
    NotWorkEquipment,
}


/// <summary>装置の「加工が終わった」を受けた結果。</summary>
public enum ProcessingFinishedResult
{
    /// <summary>工程を1つ進め、取りに来るのを待っているとした。</summary>
    Recorded,

    /// <summary>もう加工が終わったとしてある（重なって届いた）。記録は変えない。</summary>
    AlreadyFinished,

    /// <summary>そのワークがない。記録は変えない。</summary>
    WorkNotFound,

    /// <summary>そのワークは、その装置の上にない。記録は変えない。</summary>
    WorkNotOnDevice,

    /// <summary>その装置に、ワークの設定がない（出す形がわからない）。記録は変えない（基本の原則2）。</summary>
    DeviceNotHandlingWorks,
}

/// <summary>ワークの進み具合。</summary>
public abstract record WorkStage
{
    private protected WorkStage()
    {
    }
}

/// <summary>入庫したが、レシピ・サイズ・優先度の指定を待っている（運ばない）。</summary>
public sealed record AwaitingDesignation : WorkStage
{
    internal AwaitingDesignation()
    {
    }
}

/// <summary>指定が済んだ。レシピは入庫のときに写したもの（あとで直しても変わらない）。</summary>
/// <param name="CompletedSteps">終わった工程の数（0 なら、最初の工程へ運ぶのを待っている）。0 からレシピの工程の数までに限る。</param>
public sealed record WorkDesignated(Recipe Recipe, WorkSizeId Size, WorkPriority Priority, int CompletedSteps) : WorkStage
{
    /// <summary>終わった工程の数。<c>with</c> で変えるときも、範囲を確かめる。</summary>
    public int CompletedSteps
    {
        get;
        init => field = InRange(value, Recipe);
    } = InRange(CompletedSteps, Recipe);

    private static int InRange(int completedSteps, Recipe recipe)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentOutOfRangeException.ThrowIfNegative(completedSteps);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(completedSteps, recipe.Steps.Count);
        return completedSteps;
    }
}

/// <summary>
/// ワークの入庫のもと（このシステムが、そのワークを初めて知ったところ）。ローダーに入庫したか、上位が「この装置の上にある」と知らせたか
/// （docs/domain/host-link.md「上位からの搬送の頼み」。知らない ID で、搬送元に装置を添えた頼み）。
/// </summary>
public abstract record WorkEntrySource
{
    private protected WorkEntrySource()
    {
    }

    /// <summary>ローダーに入庫した。</summary>
    public static WorkEntrySource Loader(LoaderSerialNumber loader) => new EnteredAtLoader(loader);

    /// <summary>上位が、この装置の上にあると知らせた。</summary>
    public static WorkEntrySource Device(DeviceSerialNumber device) => new ReportedOnDevice(device);
}

/// <summary>ローダーに入庫した（出庫は、このローダーへ戻す）。</summary>
public sealed record EnteredAtLoader : WorkEntrySource
{
    internal EnteredAtLoader(LoaderSerialNumber loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        SerialNumber = loader;
    }

    public LoaderSerialNumber SerialNumber { get; }
}

/// <summary>
/// 上位が、この装置の上にあると知らせた（上位と連携しているとき。運ぶ先は、上位が決める）。
/// このシステムが運ぶ先を決めるとき（インテグレーテッド）は、入庫の指定を断る（戻すローダーが決まらないため。docs/domain/host-link.md「モードを変えたとき」）。
/// </summary>
public sealed record ReportedOnDevice : WorkEntrySource
{
    internal ReportedOnDevice(DeviceSerialNumber device)
    {
        ArgumentNullException.ThrowIfNull(device);
        SerialNumber = device;
    }

    public DeviceSerialNumber SerialNumber { get; }
}

/// <summary>ワークの記録。</summary>
/// <param name="Number">変わらない内部の番号（ID を直しても変わらない）。</param>
/// <param name="Form">今の形（フレームに載っているか）。</param>
/// <param name="EntrySource">入庫のもと（ローダーに入庫したなら、出庫は、そのローダーへ戻す）。</param>
/// <param name="WaitingSince">今の待ち（指定のあと、運ばれるのを待ち始めた）時刻。</param>
public sealed record WorkRecord(WorkNumber Number, WorkId Id, WorkForm Form, WorkLocation Location, WorkEntrySource EntrySource, DateTimeOffset EnteredAt, DateTimeOffset WaitingSince, WorkStage Stage)
{
    /// <summary>ID の出どころ（読んだ ID か、仮の ID か）。仮の ID だけ、本当の ID に直せる。</summary>
    public WorkIdOrigin Origin { get; init; } = WorkIdOrigin.Read;

    /// <summary>
    /// 直す前の ID（仮の ID を本当の ID に直したら、直す前の仮の ID）。装置やローダーは伝えられた ID で知らせるので、
    /// 直す前の ID で届いた知らせも、このワークのものとして受ける（docs/domain/system.md「外部とのやり取りと、再起動の決まり」）。
    /// </summary>
    public PreviousWorkIds PreviousIds { get; init; } = PreviousWorkIds.None;

    /// <summary>
    /// 運ぶ先の候補。運ぶのを待っていなければ空。
    /// 入庫して指定が済んだワーク（ローダーの上で、まだ工程が終わっていない）は、最初の工程の装置。
    /// 装置の上で加工が終わったワークは、次の工程の装置（すべての工程が終わったら、入庫したローダー）。
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// すべての工程が終わったワークの、入庫のもとがローダーでないとき（出庫先が決まっていない。推測で運ばない。
    /// 入庫のもとが装置のワークには、指定を受け付けないので、ふつうは起きない）。
    /// </exception>
    public IReadOnlyList<WorkAcceptor> NextAcceptors() => (Stage, Location) switch
    {
        (WorkDesignated { CompletedSteps: 0 } designated, OnLoader) => DevicesOf(designated.Recipe.Steps[0]),
        (WorkDesignated designated, OnDevice { Phase: DeviceWorkPhase.Finished }) => designated.CompletedSteps < designated.Recipe.Steps.Count
            ? DevicesOf(designated.Recipe.Steps[designated.CompletedSteps])
            : [ExitAcceptor()],
        _ => [],
    };

    /// <summary>出庫先（入庫したローダーへ戻す）。</summary>
    private WorkAcceptor ExitAcceptor() => EntrySource switch
    {
        EnteredAtLoader { SerialNumber: var loader } => WorkAcceptor.Loader(loader),
        ReportedOnDevice { SerialNumber: var device } =>
            throw new InvalidOperationException($"ワーク {Id} の入庫のもとは装置 {device} なので、出庫先が決まっていません（上位が運ぶ先を決めるワークです）。"),
        _ => throw new InvalidOperationException($"知らない、入庫のもとです（{EntrySource}）。"),
    };

    private static WorkAcceptor[] DevicesOf(RecipeStep step) => [.. step.Devices.Select(d => WorkAcceptor.Device(d.Device))];
}

/// <summary>ワークの、直す前の ID（直した順。直していなければ空）。中身の並びで比べる。</summary>
public sealed record PreviousWorkIds
{
    private PreviousWorkIds(IReadOnlyList<WorkId> ids) => Ids = ids;

    /// <summary>まだ直していない。</summary>
    public static PreviousWorkIds None { get; } = new([]);

    /// <summary>直す前の ID（直した順）。</summary>
    public IReadOnlyList<WorkId> Ids { get; }

    /// <summary>直す前の ID を、直した順に並べたもの。</summary>
    public static PreviousWorkIds Of(IEnumerable<WorkId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        WorkId[] list = [.. ids];
        if (list.Any(id => id is null))
        {
            throw new ArgumentException("直す前の ID に、空のものがあります。", nameof(ids));
        }

        return list.Length == 0 ? None : new(list);
    }

    /// <summary>その ID が、直す前の ID のどれかか。</summary>
    public bool Contains(WorkId id) => Ids.Contains(id);

    /// <summary>もう1つ直した（<paramref name="before"/> は、直す前の ID）。</summary>
    public PreviousWorkIds Adding(WorkId before)
    {
        ArgumentNullException.ThrowIfNull(before);
        return new([.. Ids, before]);
    }

    public bool Equals(PreviousWorkIds? other) => other is not null && Ids.SequenceEqual(other.Ids);

    public override int GetHashCode()
    {
        var hash = default(HashCode);
        foreach (var id in Ids)
        {
            hash.Add(id);
        }

        return hash.ToHashCode();
    }

    public override string ToString() => string.Join("、", Ids);
}

/// <summary>運ぶ先の「受け入れできる」の知らせを、ワークのために取っておいたもの（搬送を頼む前に取る。DB に残さない）。</summary>
public sealed record WorkReservation(WorkId Work, WorkAcceptor Acceptor);

/// <summary>知らせを予約する頼みの結果。</summary>
public enum ReservationResult
{
    Reserved,

    /// <summary>そのワークがないか、運ぶのを待っていない（加工している、もう予約した、など）。</summary>
    WorkNotWaiting,

    /// <summary>その相手は、そのワークの運ぶ先の候補でない。</summary>
    NotNextDestination,

    /// <summary>その相手の、まだ使っていない知らせがない（ないか、ほかのワークが予約した）。</summary>
    AcceptanceNotOpen,
}

/// <summary>ワークの ID の出どころ。</summary>
public enum WorkIdOrigin
{
    /// <summary>ローダーが読んだ ID（または、仮の ID から直した ID）。</summary>
    Read,

    /// <summary>システムが付けた仮の ID。</summary>
    Temporary,
}

/// <summary>所在の手直しの結果。</summary>
public enum LocationCorrectionResult
{
    Corrected,

    /// <summary>そのワークがない。</summary>
    WorkNotFound,

    /// <summary>異常のワーク（所在不明、AGV の中、装置の上で要確認）でない。</summary>
    NotAbnormal,

    /// <summary>まだ指定を待っている（レシピがない）。</summary>
    NotDesignated,

    /// <summary>そのローダーか装置に、ワークの設定がない。</summary>
    PlaceNotConfigured,

    /// <summary>終わった工程の数が、0 からレシピの工程の数の間にない。</summary>
    StepsOutOfRange,

    /// <summary>所在と終わった工程の数が、レシピと合わない。</summary>
    DoesNotFitRecipe,
}

/// <summary>ローダーの「取り出された」を受けた結果。</summary>
public enum TakenOutResult
{
    /// <summary>ワークを記録から外した。</summary>
    Removed,

    /// <summary>そのワークがない（もう外した、など）。何もしない。</summary>
    WorkNotFound,

    /// <summary>そのワークは、そのローダーの上にない。記録は変えない（画面で知らせる）。</summary>
    WorkNotOnLoader,
}

/// <summary>ワークの記録を変える頼み（優先度、ID、取り除いた）の結果。</summary>
public enum WorkChangeResult
{
    Saved,

    /// <summary>そのワークがない。</summary>
    NotFound,

    /// <summary>まだ指定を待っている（優先度は、指定のあとで変える）。</summary>
    NotDesignated,

    /// <summary>直そうとした ID のワークが、すでにある。</summary>
    AlreadyRegistered,

    /// <summary>仮の ID でないので、直せない。</summary>
    NotTemporary,
}

/// <summary>ローダーの「入庫した」を受けた結果。</summary>
public abstract record WorkEntryResult
{
    private protected WorkEntryResult()
    {
    }
}

/// <summary>読んだ ID で記録した。</summary>
public sealed record WorkEntered(WorkId Work) : WorkEntryResult;

/// <summary>読めない、または同じ ID があるので、仮の ID で記録した（画面とログで知らせる）。</summary>
public sealed record WorkEnteredTemporarily(WorkId Work, TemporaryIdReason Reason) : WorkEntryResult;

/// <summary>登録にない、または設定のないローダーなので、受け付けなかった（入庫する形がわからない）。</summary>
public sealed record EntryLoaderUnknown(LoaderSerialNumber Loader) : WorkEntryResult;

/// <summary>仮の ID を付けたわけ。</summary>
public abstract record TemporaryIdReason
{
    private protected TemporaryIdReason()
    {
    }

    /// <summary>ID を読めなかった。</summary>
    public static TemporaryIdReason Unreadable { get; } = new IdUnreadable();
}

/// <summary>ID を読めなかった。</summary>
public sealed record IdUnreadable : TemporaryIdReason
{
    internal IdUnreadable()
    {
    }
}

/// <summary>読んだ ID のワークが、すでにある。</summary>
public sealed record IdDuplicated(WorkId Read) : TemporaryIdReason;

/// <summary>入庫したワークに、レシピ・サイズ・優先度を指定した結果。</summary>
public enum DesignationResult
{
    Designated,

    /// <summary>そのワークがない。</summary>
    WorkNotFound,

    /// <summary>もう指定してある（優先度は、あとから変える操作で変える）。</summary>
    AlreadyDesignated,

    RecipeNotFound,

    SizeNotFound,

    /// <summary>レシピの最初の工程の装置が受け取る形が、ワークの形と合わない。</summary>
    InputFormMismatch,

    /// <summary>レシピの最後の工程の装置が出す形が、入庫したローダーの出庫する形と合わない。</summary>
    OutputFormMismatch,

    /// <summary>この現場では、上位システムが指定する（画面からは指定しない）。</summary>
    DesignatedByUpstream,

    /// <summary>入庫のもとがローダーでない（上位が、装置の上にあると知らせたワーク）。出庫先が決まらないので、指定できない。</summary>
    EntrySourceNotLoader,

    /// <summary>この現場では、画面で指定する（上位システムの側からは指定しない）。</summary>
    DesignatedOnScreen,
}

/// <summary>指定を取り消す頼みの結果（docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）。</summary>
public enum DesignationWithdrawal
{
    /// <summary>取り消した（指定を待っているに戻した）。</summary>
    Withdrawn,

    /// <summary>そのワークがない。</summary>
    WorkNotFound,

    /// <summary>まだ指定を待っている（取り消す指定がない）。</summary>
    NotDesignated,

    /// <summary>
    /// もう運び始めた（運ぶ先の知らせを予約した、AGV の中、装置の上、工程を終えた、所在不明）。取り消さない。
    /// </summary>
    AlreadyMoving,
}

/// <summary>上位が「この装置の上にある」と知らせたワークを、記録した結果。</summary>
public enum DeviceEntryResult
{
    /// <summary>その装置の上にあるものとして、記録した。</summary>
    Recorded,

    /// <summary>その ID のワークが、すでにある。記録は変えない。</summary>
    AlreadyRegistered,

    /// <summary>その装置に、ワークの設定がない（出す形がわからない）。記録は変えない。</summary>
    DeviceNotHandlingWorks,
}

/// <summary>上位が「このローダーの上にある」と知らせたワークを、記録した結果。</summary>
public enum LoaderEntryResult
{
    /// <summary>そのローダーの上にあるものとして、記録した。</summary>
    Recorded,

    /// <summary>その ID のワークが、すでにある。記録は変えない。</summary>
    AlreadyRegistered,

    /// <summary>そのローダーが登録にないか、ワークの設定がない（入庫する形がわからない）。記録は変えない。</summary>
    LoaderNotHandlingWorks,
}

/// <summary>ワークの記録の窓口（入庫と指定。運ぶのは、ワークの搬送計画）。</summary>
public interface IWorkLedger
{
    /// <summary>ワークの記録（ID の順）。</summary>
    IReadOnlyList<WorkRecord> Works();

    /// <summary>ローダーの「入庫した」を受ける。</summary>
    Task<WorkEntryResult> ReportEnteredAsync(LoaderSerialNumber loader, ReadWorkId read, CancellationToken cancellationToken);

    /// <summary>
    /// 上位が「この装置の上にある」と知らせた、まだ知らないワークを記録する（上位と連携しているとき。docs/domain/host-link.md「上位からの搬送の頼み」）。
    /// 形は装置の出す形、所在は装置の上（加工の段階は知らないので、加工中のまま持つ）、入庫のもとはその装置。
    /// </summary>
    Task<DeviceEntryResult> ReportFoundOnDeviceAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken);

    /// <summary>
    /// 上位が「このローダーの上にある」と知らせた、まだ知らないワークを記録する（上位と連携しているとき。docs/domain/host-link.md「モードごとの原則に合わせて決めたこと」）。
    /// ローダーの「入庫した」と同じ記録（形はローダーの入庫する形、入庫のもとはそのローダー）を作るが、仮の ID は付けず、置ける数は見ず、超えても知らせない。
    /// </summary>
    Task<LoaderEntryResult> ReportFoundOnLoaderAsync(LoaderSerialNumber loader, WorkId work, CancellationToken cancellationToken);

    /// <summary>入庫したワークに、レシピ・サイズ・優先度を指定する（レシピは写して持つ）。</summary>
    Task<DesignationResult> DesignateAsync(WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken);

    /// <summary>
    /// 入庫したワークに、上位システムの側から、レシピ・サイズ・優先度を指定する（確かめは <see cref="DesignateAsync"/> と同じ。
    /// 入庫の指定をするもとが「画面」の現場では、断る：<see cref="DesignationResult.DesignatedOnScreen"/>）。
    /// 上位システムの代わりに指定するとき（上位システムとつながっていないあいだの画面）も、この口を使う。だれの代わりかを決めるのは、呼ぶ側。
    /// </summary>
    Task<DesignationResult> DesignateAsUpstreamAsync(WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken);

    /// <summary>
    /// まだ運び始めていないワーク（入庫したローダーの上で、最初の工程へ運ぶのを待っていて、運ぶ先の知らせをまだ予約していない）の指定を取り消し、
    /// 指定を待っているに戻す。
    /// </summary>
    Task<DesignationWithdrawal> WithdrawDesignationAsync(WorkId work, CancellationToken cancellationToken);

    /// <summary>指定が済んだワークの優先度を変える（これから頼む搬送から効く）。</summary>
    Task<WorkChangeResult> ChangePriorityAsync(WorkId work, WorkPriority priority, CancellationToken cancellationToken);

    /// <summary>仮の ID を、本当の ID に直す。</summary>
    Task<WorkChangeResult> ReplaceTemporaryIdAsync(WorkId temporary, WorkId actual, CancellationToken cancellationToken);

    /// <summary>人が取り除いたワークを、記録から外す。</summary>
    Task<WorkChangeResult> RemoveAsync(WorkId work, CancellationToken cancellationToken);

    /// <summary>ローダーの「取り出された」を受ける（取り出したワークの ID が添えられて届く）。ワークを記録から外す（システムの外へ出た）。</summary>
    Task<TakenOutResult> ReportTakenOutAsync(LoaderSerialNumber loader, WorkId work, CancellationToken cancellationToken);

    /// <summary>
    /// 異常のワーク（所在不明、AGV の中、装置の上で要確認）の所在と、終わった工程の数を、人が直す（形は所在に合わせる。予約は解き、レシピの続きから運ぶ）。
    /// </summary>
    /// <param name="location">ローダーの上（<see cref="OnLoader"/>）か、装置の上で加工中・加工が終わった（<see cref="OnDevice"/>）。</param>
    /// <exception cref="ArgumentException">ほかの所在（要確認、AGV の中、所在不明）を渡したとき。</exception>
    Task<LocationCorrectionResult> CorrectLocationAsync(WorkId work, WorkLocation location, int completedSteps, CancellationToken cancellationToken);

    /// <summary>
    /// 異常のワーク（所在不明、AGV の中、装置の上で要確認）の所在だけを、人が直す（上位の頼みで運ぶワーク。レシピを持たないので、進み具合は見ず、変えない）。
    /// 所在は、ローダーの上か、装置の上で加工中にする（加工の段階は知らないので、上位の頼みで降ろしたときと同じ）。形は、次に運ぶときの搬送元の形
    /// （装置は出す形、ローダーは入庫する形）に合わせ、予約は解く。所在が変わったことは <see cref="WorkLocationChanged"/> で知らせる（上位への報告のもと）。
    /// </summary>
    /// <param name="place">今あるところ（ローダーか装置）。</param>
    /// <returns>
    /// <see cref="LocationCorrectionResult.Corrected"/>、<see cref="LocationCorrectionResult.WorkNotFound"/>、<see cref="LocationCorrectionResult.NotAbnormal"/>、
    /// <see cref="LocationCorrectionResult.PlaceNotConfigured"/> のどれか。
    /// </returns>
    Task<LocationCorrectionResult> CorrectPlaceAsync(WorkId work, WorkAcceptor place, CancellationToken cancellationToken);

    /// <summary>まだ使っていない「受け入れできる」の知らせ。</summary>
    IReadOnlyList<AcceptanceSignal> Acceptances();

    /// <summary>
    /// まだ使っていない「受け入れできる」の知らせを、すべて捨てる（ワークの搬送のモードを変えて再起動したとき。docs/domain/host-link.md「モードを変えたとき」）。
    /// ワークの記録（所在、レシピ、終わった工程の数など）は変えない。
    /// </summary>
    /// <returns>捨てた知らせの数（なければ 0）。</returns>
    Task<int> ForgetAcceptancesAsync(CancellationToken cancellationToken);

    /// <summary>装置の「受け入れできる」を受ける（知らせ1回で1個）。</summary>
    Task<SignalResult> ReportDeviceAcceptingAsync(DeviceSerialNumber device, CancellationToken cancellationToken);

    /// <summary>ローダーの「出庫を受け入れできる」を受ける（知らせ1回で1個）。</summary>
    Task<SignalResult> ReportLoaderAcceptingAsync(LoaderSerialNumber loader, CancellationToken cancellationToken);

    /// <summary>装置の「加工が終わった」を受ける（加工のリクエストで渡したワークの ID が添えられて届く）。ワークの形は、装置の出す形になる。</summary>
    Task<ProcessingFinishedResult> ReportProcessingFinishedAsync(DeviceSerialNumber device, WorkId work, CancellationToken cancellationToken);

    /// <summary>予約した知らせ（DB に残さない。再起動したら、知らせはまだ使っていないに戻る）。</summary>
    IReadOnlyList<WorkReservation> Reservations();

    /// <summary>
    /// 搬送を頼む前に、運ぶ先の知らせをワークのために予約する（ワークは運ぶ予定になり、ほかのワークはその知らせを使えない）。
    /// ワークは、変わらない内部の番号で指す（選んだあとに ID を直されても、同じワークを指す）。
    /// </summary>
    Task<ReservationResult> ReserveAsync(WorkNumber work, WorkAcceptor acceptor, CancellationToken cancellationToken);

    /// <summary>予約を解く（搬送を頼めなかった、割り当て前に取りやめた）。予約がなければ何もしない。ワークは、変わらない内部の番号で指す。</summary>
    Task ReleaseAsync(WorkNumber work, CancellationToken cancellationToken);

    /// <summary>
    /// 記録から外したワーク（取り出された、人が取り除いた）の、外したときの ID（変わらない内部の番号ごと）。新しいほうから決めた件数まで、メモリーにだけ持つ
    /// （搬送の途中で外したワークを、搬送の一覧に外したときの ID で出すため。再起動の前の搬送は残らないので、再起動したら忘れる）。
    /// </summary>
    IReadOnlyDictionary<WorkNumber, WorkId> RemovedWorks();
}

/// <summary>ワークを画面や知らせに出すときの名前。</summary>
public static class WorkDisplayNames
{
    /// <summary>記録から外したワーク：外したときの ID に「（記録から外した）」を添える（docs/domain/system.md「外部とのやり取りと、再起動の決まり」）。</summary>
    public static string Removed(WorkId lastId)
    {
        ArgumentNullException.ThrowIfNull(lastId);
        return $"{lastId}（記録から外した）";
    }
}
