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

    public override string ToString() => Value;
}

/// <summary>ローダーが読んだワークの ID（読めなかったときも）。</summary>
public abstract record ReadWorkId
{
    private protected ReadWorkId()
    {
    }

    /// <summary>読めなかった。</summary>
    public static ReadWorkId Unreadable { get; } = new WorkIdUnreadable();

    public static ReadWorkId Of(WorkId id) => new WorkIdRead(id);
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
/// <param name="CompletedSteps">終わった工程の数（0 なら、最初の工程へ運ぶのを待っている）。</param>
public sealed record WorkDesignated(Recipe Recipe, WorkSizeId Size, WorkPriority Priority, int CompletedSteps) : WorkStage;

/// <summary>ワークの記録。</summary>
/// <param name="Form">今の形（フレームに載っているか）。</param>
/// <param name="EntryLoader">入庫したローダー（出庫は、ここへ戻す）。</param>
/// <param name="WaitingSince">今の待ち（指定のあと、運ばれるのを待ち始めた）時刻。</param>
public sealed record WorkRecord(WorkId Id, WorkForm Form, WorkLocation Location, LoaderSerialNumber EntryLoader, DateTimeOffset EnteredAt, DateTimeOffset WaitingSince, WorkStage Stage)
{
    /// <summary>ID の出どころ（読んだ ID か、仮の ID か）。仮の ID だけ、本当の ID に直せる。</summary>
    public WorkIdOrigin Origin { get; init; } = WorkIdOrigin.Read;
}

/// <summary>ワークの ID の出どころ。</summary>
public enum WorkIdOrigin
{
    /// <summary>ローダーが読んだ ID（または、仮の ID から直した ID）。</summary>
    Read,

    /// <summary>システムが付けた仮の ID。</summary>
    Temporary,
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
}

/// <summary>ワークの記録の窓口（入庫と指定。運ぶのは、ワークの搬送計画）。</summary>
public interface IWorkLedger
{
    /// <summary>ワークの記録（ID の順）。</summary>
    IReadOnlyList<WorkRecord> Works();

    /// <summary>ローダーの「入庫した」を受ける。</summary>
    Task<WorkEntryResult> ReportEnteredAsync(LoaderSerialNumber loader, ReadWorkId read, CancellationToken cancellationToken);

    /// <summary>入庫したワークに、レシピ・サイズ・優先度を指定する（レシピは写して持つ）。</summary>
    Task<DesignationResult> DesignateAsync(WorkId work, RecipeId recipe, WorkSizeId size, WorkPriority priority, CancellationToken cancellationToken);

    /// <summary>指定が済んだワークの優先度を変える（これから頼む搬送から効く）。</summary>
    Task<WorkChangeResult> ChangePriorityAsync(WorkId work, WorkPriority priority, CancellationToken cancellationToken);

    /// <summary>仮の ID を、本当の ID に直す。</summary>
    Task<WorkChangeResult> ReplaceTemporaryIdAsync(WorkId temporary, WorkId actual, CancellationToken cancellationToken);

    /// <summary>人が取り除いたワークを、記録から外す。</summary>
    Task<WorkChangeResult> RemoveAsync(WorkId work, CancellationToken cancellationToken);
}
