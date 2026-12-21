using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Works.Domain;

/// <summary>ワークの記録のまとまり（ID の順）と、最後に付けた仮の ID の通し番号、まだ使っていない「受け入れできる」の知らせ。</summary>
internal sealed record WorkLedgerSnapshot(IReadOnlyList<WorkRecord> Works, int LastTemporaryNumber)
{
    public static WorkLedgerSnapshot Empty { get; } = new([], 0);

    /// <summary>まだ使っていない「受け入れできる」の知らせ（相手ごとに1つまで）。</summary>
    public IReadOnlyList<AcceptanceSignal> Acceptances { get; init; } = [];

    /// <summary>予約した知らせ（ワークごとに1つまで。DB に残さない）。</summary>
    public IReadOnlyList<WorkReservation> Reservations { get; init; } = [];

    /// <summary>最後に付けた、ワークの変わらない内部の番号（まだ付けていなければ 0）。</summary>
    public long LastWorkNumber { get; init; }

    /// <summary>覚えておく、記録から外したワークの件数。</summary>
    public const int RemovedWorksKept = 1000;

    /// <summary>記録から外したワークと、外したときの ID（外した順。新しいほうから <see cref="RemovedWorksKept"/> 件まで。DB に残さない）。</summary>
    public IReadOnlyList<RemovedWork> RemovedWorks { get; init; } = [];

    public WorkLedgerSnapshot Sorted() => this with { Works = [.. Works.OrderBy(w => w.Id.Value, StringComparer.Ordinal)] };

    /// <summary>そのワークの記録（なければ null）。</summary>
    public WorkRecord? Find(WorkId work) => Works.FirstOrDefault(w => w.Id == work);

    /// <summary>
    /// 装置やローダーが、ワークの ID で知らせてきたワークの記録（なければ null）。今の ID を先に見て、なければ直す前の ID で探す
    /// （現場は伝えられた ID で知らせるので、ID を直す前に伝えた ID で届くことがある）。
    /// </summary>
    public WorkRecord? FindReported(WorkId work) => Find(work) ?? Works.FirstOrDefault(w => w.PreviousIds.Contains(work));

    /// <summary>その内部の番号のワークの記録（なければ null）。</summary>
    public WorkRecord? Find(WorkNumber work) => Works.FirstOrDefault(w => w.Number == work);

    /// <summary><paramref name="before"/> の記録を外し、<paramref name="after"/> を加える（同じ ID なら置き換える。ID の順は保たない）。</summary>
    public WorkLedgerSnapshot Replace(WorkId before, WorkRecord after) => this with { Works = [.. Works.Where(w => w.Id != before), after] };

    /// <summary>同じ ID の記録を置き換える（ID の順は保たない）。</summary>
    public WorkLedgerSnapshot Replace(WorkRecord after) => Replace(after.Id, after);

    /// <summary>そのワークの記録を外す。</summary>
    public WorkLedgerSnapshot Without(WorkId work) => this with { Works = [.. Works.Where(w => w.Id != work)] };

    /// <summary>
    /// その相手（ローダーか装置）を使うワークがあるか（<see cref="AcceptorKind.IsUsedBy"/>）。予定も数える数え方なら、いる・戻る予定・行く予定。
    /// 今あるものと運んでいる途中だけの数え方なら、いるワークと、そこへ運んでいる途中の搬送（予約した運ぶ先と、頼んだ側から読んだ搬送先）。
    /// </summary>
    public bool Uses(WorkAcceptor place, WorkUsageCounting counting)
    {
        ArgumentNullException.ThrowIfNull(counting);
        var kind = AcceptorKind.Of(place);
        return Works.Any(w => kind.IsUsedBy(w, Reservations.FirstOrDefault(r => r.Work == w.Id)?.Acceptor, counting))
            || counting switch
            {
                WorkUsageCounting.CountingPlans => false,
                WorkUsageCounting.CountingPresence { OnTheWayTo: var onTheWayTo } => onTheWayTo().Contains(place),
                _ => throw new ArgumentOutOfRangeException(nameof(counting), counting, "知らない、使っているの数え方です。"),
            };
    }

    /// <summary>記録から外したワークの、外したときの ID を覚える（新しいほうから <see cref="RemovedWorksKept"/> 件まで。古いものから忘れる）。</summary>
    public WorkLedgerSnapshot RememberingRemoved(WorkRecord removed) =>
        this with { RemovedWorks = [.. RemovedWorks.Append(new RemovedWork(removed.Number, removed.Id)).TakeLast(RemovedWorksKept)] };

    /// <summary>そのサイズを指定したワークがあるか。</summary>
    public bool UsesSize(WorkSizeId size) => Works.Any(w => w.Stage is WorkDesignated { Size: var used } && used == size);

    /// <summary>そのワークの予約を解く（知らせは、ほかのワークが使える）。</summary>
    public WorkLedgerSnapshot ReleasingReservationOf(WorkId work) => this with { Reservations = [.. Reservations.Where(r => r.Work != work)] };
}

/// <summary>
/// ワークの設定を変えてよいかを確かめるための、今のワークの記録と、「使っている」の数え方（ワークの記録のロックの中で渡す）。
/// </summary>
internal sealed record WorksInUse(WorkLedgerSnapshot Ledger, WorkUsageCounting Counting)
{
    /// <summary>ワークがない（ワークの記録をつなぐ前）。</summary>
    public static WorksInUse None { get; } = new(WorkLedgerSnapshot.Empty, WorkUsageCounting.PresentAndPlanned);

    /// <summary>その相手（ローダーか装置）を、ワークが使っているか。</summary>
    public bool Uses(WorkAcceptor place) => Ledger.Uses(place, Counting);

    /// <summary>そのサイズを指定したワークがあるか。</summary>
    public bool UsesSize(WorkSizeId size) => Ledger.UsesSize(size);
}

/// <summary>記録から外したワークの、変わらない内部の番号と、外したときの ID。</summary>
internal sealed record RemovedWork(WorkNumber Number, WorkId LastId);

/// <summary>ワークの記録を変えるときに、保存すること（決めた順に保存し、すべて保存できたら記録を入れ替える）。</summary>
internal abstract record LedgerWrite
{
    private LedgerWrite()
    {
    }

    /// <summary>加えるか、同じ ID の記録を書き換える。</summary>
    internal sealed record SaveWork(WorkRecord Work) : LedgerWrite;

    /// <summary>最後に付けた仮の ID の通し番号を残す。</summary>
    internal sealed record SaveTemporaryNumber(int Number) : LedgerWrite;

    /// <summary>最後に付けた、ワークの変わらない内部の番号を残す。</summary>
    internal sealed record SaveWorkNumber(long Number) : LedgerWrite;

    internal sealed record DeleteWork(WorkId Work) : LedgerWrite;

    /// <summary>ワークの ID を変える（古い ID の記録を消し、新しい ID で残す）。</summary>
    internal sealed record RenameWork(WorkId Before, WorkRecord After) : LedgerWrite;

    internal sealed record SaveAcceptance(AcceptanceSignal Acceptance) : LedgerWrite;

    /// <summary>使い切った「受け入れできる」の知らせを消す。</summary>
    internal sealed record DeleteAcceptance(WorkAcceptor Acceptor) : LedgerWrite;
}

/// <summary>ワークの記録を変えたあとに、ロックの外で知らせること（イベントにするのは Application）。</summary>
internal abstract record LedgerNotice
{
    private LedgerNotice()
    {
    }

    /// <summary>運ぶのを待っているワークか知らせが変わった。</summary>
    /// <param name="Correlation">一連の流れの ID（<c>work:…</c>、<c>device:…</c>、<c>loader:…</c>）。</param>
    internal sealed record WaitingChanged(string Correlation) : LedgerNotice;

    /// <summary>入庫した（仮の ID を付けたか、ローダーに置ける数を超えたかを、1つのきっかけとして知らせる）。</summary>
    /// <param name="OnLoader">入庫したあとの、そのローダーの上のワークの数。</param>
    internal sealed record Entered(LoaderSerialNumber Loader, WorkEntryResult Result, int OnLoader, int Capacity) : LedgerNotice
    {
        /// <summary>置ける数を超えた（知らせを正として受け付けた）。</summary>
        public bool Overfilled => OnLoader > Capacity;
    }

    /// <summary>ワークを記録から外した（外す前の記録）。待っているワークが変わったことも知らせる。</summary>
    internal sealed record Removed(WorkRecord Work, WorkRemovalCause Cause) : LedgerNotice;

    /// <summary>仮の ID を、本当の ID に直した（上位へ報告するもと。2026-12-16）。</summary>
    internal sealed record Renamed(WorkNumber Number, WorkId Temporary, WorkId Actual) : LedgerNotice;

    /// <summary>「取り出された」が、そのローダーの上にないワークについて届いた。</summary>
    internal sealed record TakenOutMismatch(LoaderSerialNumber Loader, WorkId Work) : LedgerNotice;

    /// <summary>「加工が終わった」が、記録と合わないワークについて届いた。</summary>
    internal sealed record ProcessingFinishedMismatch(DeviceSerialNumber Device, WorkId Work, ProcessingFinishedResult Result) : LedgerNotice;

    /// <summary>登録がないか、ワークの設定がないローダーから「入庫した」が届いた。</summary>
    internal sealed record EntryFromUnknownLoader(LoaderSerialNumber Loader, ReadWorkId Read) : LedgerNotice;

    /// <summary>持てる数の空きがないはずなのに「受け入れできる」が届いた。</summary>
    internal sealed record OverCapacity(DeviceSerialNumber Device, int Held, int Capacity) : LedgerNotice;

    /// <summary>ワークを所在不明にした（所在不明にしたことの知らせ <c>WorkLost</c> は、この知らせからだけ出す）。</summary>
    internal sealed record Lost(WorkId Work, WorkLostReason Reason) : LedgerNotice
    {
        /// <summary>一連の流れの ID（ふつうは <c>work:…</c>。受け渡しの途中の取りやめなら <c>transport:…</c>）。</summary>
        public string Correlation { get; init; } = CorrelationIds.Of("work", Work);
    }
}

/// <summary>ワークの記録への頼みを決めた結果：頼みへの答え、次の記録、保存すること（順に）、知らせること（順に）。</summary>
internal sealed record LedgerDecision<TResult>(TResult Result, WorkLedgerSnapshot Next)
{
    public IReadOnlyList<LedgerWrite> Writes { get; init; } = [];

    public IReadOnlyList<LedgerNotice> Notices { get; init; } = [];
}

/// <summary><see cref="LedgerDecision{TResult}"/> を作る小道具。</summary>
internal static class LedgerDecision
{
    /// <summary>記録を変えず、何も知らせない。</summary>
    public static LedgerDecision<TResult> Unchanged<TResult>(TResult result, WorkLedgerSnapshot current) => new(result, current);
}

/// <summary>判断に要る、ワークの設定の写し（読んだときのもの）。</summary>
/// <param name="Loaders">設定のあるローダーの、ワークの設定。</param>
internal sealed record WorkSettingsView(
    DesignationSource Source,
    IReadOnlyList<Recipe> Recipes,
    IReadOnlyList<WorkSizeId> Sizes,
    IReadOnlyDictionary<DeviceSerialNumber, DeviceWorkSetting> Devices,
    IReadOnlyDictionary<LoaderSerialNumber, LoaderWorkSetting> Loaders);
