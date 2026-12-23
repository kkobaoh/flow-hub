using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;

namespace FlowHub.Works.Tests;

/// <summary>
/// ワークの記録の決まり（副作用のない計算）を、直に確かめるテスト。今の記録から、結果・次の記録・保存すること・知らせることを返す。
/// 入出庫（<see cref="WorkEntries"/>）、指定（<see cref="WorkDesignations"/>）、手直し（<see cref="WorkCorrections.Correct"/>）、
/// 知らせと予約（<see cref="WorkSignals"/>）、受け渡しで所在を変えること（<see cref="WorkMovements"/>）。
/// </summary>
public class WorkLedgerRulesTests
{
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Fr1 = new("FR0001");
    private static readonly DeviceSerialNumber Dc1 = new("DC0001");
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset Now = Start.AddMinutes(5);
    private static readonly WorkId W1 = new("W-1");
    private static readonly WorkId W2 = new("W-2");

    private static readonly Recipe R1 = new(
        new RecipeId("R1"),
        [new RecipeStep([new RecipeStepDevice(Fr1, new DeviceDataName("d-1"))]), new RecipeStep([new RecipeStepDevice(Dc1, new DeviceDataName("d-2"))])]);

    /// <summary>ローダー LD0001（そのまま → フレーム、置ける数 1）、装置 FR0001（そのまま → フレーム）・DC0001（フレーム → フレーム）、レシピ R1、サイズ 12インチ。</summary>
    private static WorkSettingsView Settings(DesignationSource source = DesignationSource.Screen) => new(
        source,
        [R1],
        [new WorkSizeId("12インチ")],
        new DeviceWorkSetting[] { new(Fr1, WorkForm.Bare, WorkForm.Framed, 1), new(Dc1, WorkForm.Framed, WorkForm.Framed, 1) }.ToDictionary(d => d.Device),
        new Dictionary<LoaderSerialNumber, LoaderWorkSetting> { [Ld1] = new(WorkForm.Bare, WorkForm.Framed, 1) });

    private static WorkRecord Designated(WorkId id, WorkLocation location, int completed = 0) =>
        new(TestWorkNumbers.Of(id), id, WorkForm.Bare, location, WorkEntrySource.Loader(Ld1), Start, Start, new WorkDesignated(R1, new WorkSizeId("12インチ"), WorkPriority.None, completed));

    private static WorkRecord Awaiting(WorkId id) => new(TestWorkNumbers.Of(id), id, WorkForm.Bare, new OnLoader(Ld1), WorkEntrySource.Loader(Ld1), Start, Start, new AwaitingDesignation());

    private static WorkLedgerSnapshot Ledger(params WorkRecord[] works) => new WorkLedgerSnapshot(works, 0).Sorted();

    // ---- 受け入れる相手の種類 ----

    [Fact]
    public void 受け入れる相手の種類ごとに降ろしたあとの所在と受け渡しの相手と知らせの流れを決める()
    {
        var device = AcceptorKind.Of(WorkAcceptor.Device(Fr1));
        var loader = AcceptorKind.Of(WorkAcceptor.Loader(Ld1));

        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.Processing), device.Delivered());
        Assert.Equal(new OnLoader(Ld1), loader.Delivered());
        Assert.Equal(TransferPartner.Device(Fr1), device.Partner());
        Assert.Equal(TransferPartner.Loader(Ld1), loader.Partner());
        Assert.Equal("device:FR0001", device.Correlation);
        Assert.Equal("loader:LD0001", loader.Correlation);
    }

    [Theory]
    [InlineData("device", "FR0001/Finished", true)]
    [InlineData("device", "FR0001/Processing", false)] // 加工中は積まない
    [InlineData("device", "FR0001/NeedsCheck", false)]
    [InlineData("device", "DC0001/Finished", false)] // ほかの装置の上
    [InlineData("device", "LD0001", false)]
    [InlineData("loader", "LD0001", true)]
    [InlineData("loader", "LD0002", false)]
    [InlineData("loader", "FR0001/Finished", false)]
    [InlineData("loader", "AGV", false)]
    [InlineData("device", "不明", false)]
    public void 積めるのは相手のところで取りに来るのを待っているワークだけ(string kind, string location, bool expected)
    {
        var acceptor = kind == "device" ? WorkAcceptor.Device(Fr1) : WorkAcceptor.Loader(Ld1);

        Assert.Equal(expected, AcceptorKind.Of(acceptor).CanLoad(Place(location)));
    }

    [Fact]
    public void 受け渡しの相手の参照から受け入れる相手を読み読めなければ読めないとする()
    {
        Assert.Equal(WorkAcceptor.Device(Fr1), AcceptorKind.FromEndpoint(TransferPartnerReference.Of(Fr1)));
        Assert.Equal(WorkAcceptor.Loader(Ld1), AcceptorKind.FromEndpoint(TransferPartnerReference.Of(Ld1)));
        Assert.Null(AcceptorKind.FromEndpoint("station:ST0001"));
        Assert.Null(AcceptorKind.FromEndpoint("なにか"));
    }

    /// <summary>表の文字を所在にする：「AGV」は搬送 1 の AGV の中、「不明」は所在不明、ローダーはシリアルナンバーだけ、装置は「FR0001/Finished」。</summary>
    private static WorkLocation Place(string place) => place switch
    {
        "AGV" => new InAgv(new TransportId(1)),
        "不明" => new WorkLocationUnknown(WorkLostReason.IdMismatch),
        _ => place.Split('/') switch
        {
            [var loader] => new OnLoader(new LoaderSerialNumber(loader)),
            [var device, var phase] => new OnDevice(new DeviceSerialNumber(device), Enum.Parse<DeviceWorkPhase>(phase)),
            _ => throw new ArgumentException($"所在として読めません（{place}）。", nameof(place)),
        },
    };

    // ---- 入出庫 ----

    [Fact]
    public void 読めたIDで入庫しローダーに置ける数を超えたかを添えて知らせる()
    {
        var current = Ledger(Designated(W2, new OnLoader(Ld1)));

        var decision = WorkEntries.Enter(current, Ld1, ReadWorkId.Of(W1), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 1), Now);

        Assert.Equal(new WorkEntered(W1), decision.Result);
        var entered = new WorkRecord(new WorkNumber(1), W1, WorkForm.Bare, new OnLoader(Ld1), WorkEntrySource.Loader(Ld1), Now, Now, new AwaitingDesignation());
        Assert.Equal([entered.Id, W2], decision.Next.Works.Select(w => w.Id));
        Assert.Equal([new LedgerWrite.SaveWork(entered), new LedgerWrite.SaveWorkNumber(1)], decision.Writes); // 変わらない内部の番号も、一緒に残す
        var notice = Assert.IsType<LedgerNotice.Entered>(Assert.Single(decision.Notices));
        Assert.Equal((2, 1, true), (notice.OnLoader, notice.Capacity, notice.Overfilled));
    }

    [Fact]
    public void 同じIDがあるか読めなければ仮のIDを付け通し番号を先に残す()
    {
        var current = Ledger(Designated(W1, new OnDevice(Fr1, DeviceWorkPhase.Processing))) with { LastTemporaryNumber = 4 };

        var duplicated = WorkEntries.Enter(current, Ld1, ReadWorkId.Of(W1), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 5), Now);
        var unreadable = WorkEntries.Enter(current, Ld1, ReadWorkId.Unreadable, new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 5), Now);

        Assert.Equal(new WorkEnteredTemporarily(new WorkId("TMP-000005"), new IdDuplicated(W1)), duplicated.Result);
        Assert.Equal(new WorkEnteredTemporarily(new WorkId("TMP-000005"), TemporaryIdReason.Unreadable), unreadable.Result);
        Assert.Equal(5, duplicated.Next.LastTemporaryNumber);
        Assert.Equal(new LedgerWrite.SaveTemporaryNumber(5), duplicated.Writes[0]);
        Assert.Equal(WorkIdOrigin.Temporary, Assert.IsType<LedgerWrite.SaveWork>(duplicated.Writes[1]).Work.Origin);
        Assert.False(Assert.IsType<LedgerNotice.Entered>(Assert.Single(duplicated.Notices)).Overfilled);
    }

    [Fact]
    public void 再起動のときAGVの中にあったワークは所在不明にして残し知らせる()
    {
        var onAgv = Designated(W1, new InAgv(new TransportId(3)));
        var onLoader = Designated(W2, new OnLoader(Ld1));

        var decision = WorkEntries.Restart(Ledger(onAgv, onLoader));

        var lost = onAgv with { Location = new WorkLocationUnknown(WorkLostReason.RestartedOnAgv) };
        Assert.Equal([lost, onLoader], decision.Next.Works);
        Assert.Equal([new LedgerWrite.SaveWork(lost)], decision.Writes);
        Assert.Equal([new LedgerNotice.Lost(W1, WorkLostReason.RestartedOnAgv)], decision.Notices);
    }

    [Fact]
    public void 取り出されたワークはそのローダーの上にあるときだけ外し違えば食い違いを知らせる()
    {
        var reserved = Ledger(Designated(W1, new OnLoader(Ld1)), Designated(W2, new OnDevice(Fr1, DeviceWorkPhase.Finished))) with
        {
            Reservations = [new WorkReservation(W1, WorkAcceptor.Device(Fr1))],
        };

        var removed = WorkEntries.TakeOut(reserved, Ld1, W1);
        var notOnLoader = WorkEntries.TakeOut(reserved, Ld1, W2);
        var notFound = WorkEntries.TakeOut(reserved, Ld1, new WorkId("W-9"));

        Assert.Equal(TakenOutResult.Removed, removed.Result);
        Assert.Equal([W2], removed.Next.Works.Select(w => w.Id));
        Assert.Empty(removed.Next.Reservations);
        Assert.Equal([new LedgerWrite.DeleteWork(W1)], removed.Writes);
        Assert.Equal([new LedgerNotice.Removed(reserved.Works[0], WorkRemovalCause.TakenOut)], removed.Notices);

        Assert.Equal(TakenOutResult.WorkNotOnLoader, notOnLoader.Result);
        Assert.Same(reserved, notOnLoader.Next);
        Assert.Empty(notOnLoader.Writes);
        Assert.Equal([new LedgerNotice.TakenOutMismatch(Ld1, W2)], notOnLoader.Notices);

        Assert.Equal(TakenOutResult.WorkNotFound, notFound.Result);
        Assert.Empty(notFound.Notices);
    }

    [Fact]
    public void 人が取り除いたワークは所在によらず外す()
    {
        var current = Ledger(Designated(W1, new InAgv(new TransportId(1))));

        var removed = WorkEntries.Remove(current, W1);

        Assert.Equal(WorkChangeResult.Saved, removed.Result);
        Assert.Empty(removed.Next.Works);
        Assert.Equal([new LedgerNotice.Removed(current.Works[0], WorkRemovalCause.RemovedByUser)], removed.Notices);
        Assert.Equal(WorkChangeResult.NotFound, WorkEntries.Remove(current, W2).Result);
    }

    [Fact]
    public void 記録から外したワークは外したときのIDを新しいほうから1000件まで覚える()
    {
        var works = Enumerable.Range(1, 1001).Select(i => Awaiting(new WorkId($"W-{i:D4}"))).ToArray();
        var current = Ledger(works);

        foreach (var work in works)
        {
            current = WorkEntries.Remove(current, work.Id).Next;
        }

        Assert.Equal(1000, current.RemovedWorks.Count);
        Assert.DoesNotContain(current.RemovedWorks, r => r.Number == works[0].Number); // いちばん古いものから忘れる
        Assert.Equal(new RemovedWork(works[1000].Number, works[1000].Id), current.RemovedWorks[^1]);
    }

    [Fact]
    public void 取り出されたワークも外したときのIDを覚える()
    {
        var current = Ledger(Awaiting(W1));

        var taken = WorkEntries.TakeOut(current, Ld1, W1);

        Assert.Equal([new RemovedWork(TestWorkNumbers.Of(W1), W1)], taken.Next.RemovedWorks);
    }

    // ---- 指定 ----

    [Fact]
    public void 指定はレシピを写し待ち始めた時刻を指定した時刻にして知らせる()
    {
        var current = Ledger(Awaiting(W1));

        var decision = WorkDesignations.Designate(current, W1, R1.Id, new WorkSizeId("12インチ"), WorkPriority.Rank(2), Settings(), Now);

        Assert.Equal(DesignationResult.Designated, decision.Result);
        var designated = Assert.Single(decision.Next.Works);
        Assert.Equal(new WorkDesignated(R1, new WorkSizeId("12インチ"), WorkPriority.Rank(2), 0), designated.Stage);
        Assert.Equal(Now, designated.WaitingSince);
        Assert.Equal([new LedgerWrite.SaveWork(designated)], decision.Writes);
        Assert.Equal([new LedgerNotice.WaitingChanged("work:W-1")], decision.Notices);
    }

    [Fact]
    public void 指定はないワークもう指定したワーク上位システムの現場ないレシピないサイズの順に断る()
    {
        var current = Ledger(Awaiting(W1), Designated(W2, new OnLoader(Ld1)));
        DesignationResult Designate(WorkId work, string recipe = "R1", string size = "12インチ", DesignationSource source = DesignationSource.Screen) =>
            WorkDesignations.Designate(current, work, new RecipeId(recipe), new WorkSizeId(size), WorkPriority.None, Settings(source), Now).Result;

        Assert.Equal(DesignationResult.WorkNotFound, Designate(new WorkId("W-9"), source: DesignationSource.Upstream));
        Assert.Equal(DesignationResult.AlreadyDesignated, Designate(W2, source: DesignationSource.Upstream));
        Assert.Equal(DesignationResult.DesignatedByUpstream, Designate(W1, recipe: "R9", source: DesignationSource.Upstream));
        Assert.Equal(DesignationResult.RecipeNotFound, Designate(W1, recipe: "R9", size: "8インチ"));
        Assert.Equal(DesignationResult.SizeNotFound, Designate(W1, size: "8インチ"));
    }

    [Fact]
    public void 指定をするもとと違う側からの指定は断る()
    {
        var current = Ledger(Awaiting(W1));
        DesignationResult Designate(DesignationSource source, DesignationSource by) =>
            WorkDesignations.Designate(current, W1, R1.Id, new WorkSizeId("12インチ"), WorkPriority.None, Settings(source), Now, by).Result;

        Assert.Equal(DesignationResult.Designated, Designate(DesignationSource.Screen, DesignationSource.Screen));
        Assert.Equal(DesignationResult.DesignatedByUpstream, Designate(DesignationSource.Upstream, DesignationSource.Screen));
        Assert.Equal(DesignationResult.Designated, Designate(DesignationSource.Upstream, DesignationSource.Upstream)); // 上位システムの側からの指定
        Assert.Equal(DesignationResult.DesignatedOnScreen, Designate(DesignationSource.Screen, DesignationSource.Upstream)); // 画面で指定する現場では、上位からは指定しない
    }

    [Fact]
    public void 指定の取り消しはまだ運び始めていないワークを指定を待っているに戻して知らせる()
    {
        var current = Ledger(Designated(W1, new OnLoader(Ld1)));

        var decision = WorkDesignations.Withdraw(current, W1, Now);

        Assert.Equal(DesignationWithdrawal.Withdrawn, decision.Result);
        var withdrawn = Assert.Single(decision.Next.Works);
        Assert.IsType<AwaitingDesignation>(withdrawn.Stage);
        Assert.Equal(Now, withdrawn.WaitingSince);
        Assert.Equal([new LedgerWrite.SaveWork(withdrawn)], decision.Writes);
        Assert.Equal([new LedgerNotice.WaitingChanged("work:W-1")], decision.Notices);
    }

    [Fact]
    public void 指定の取り消しはないワーク指定を待っているワーク運び始めたワークでは断る()
    {
        var reserved = Ledger(Designated(W1, new OnLoader(Ld1))) with { Reservations = [new WorkReservation(W1, WorkAcceptor.Device(Fr1))] };
        DesignationWithdrawal Withdraw(WorkLedgerSnapshot current) => WorkDesignations.Withdraw(current, W1, Now).Result;

        Assert.Equal(DesignationWithdrawal.WorkNotFound, Withdraw(Ledger(Awaiting(W2))));
        Assert.Equal(DesignationWithdrawal.NotDesignated, Withdraw(Ledger(Awaiting(W1))));
        Assert.Equal(DesignationWithdrawal.AlreadyMoving, Withdraw(reserved)); // 運ぶ先の知らせを予約した（搬送を頼むところ）
        Assert.Equal(DesignationWithdrawal.AlreadyMoving, Withdraw(Ledger(Designated(W1, new InAgv(new TransportId(1))))));
        Assert.Equal(DesignationWithdrawal.AlreadyMoving, Withdraw(Ledger(Designated(W1, new OnDevice(Fr1, DeviceWorkPhase.Processing)))));
        Assert.Equal(DesignationWithdrawal.AlreadyMoving, Withdraw(Ledger(Designated(W1, new OnLoader(Ld1), completed: 2)))); // すべての工程を終えて、ローダーへ戻った
        Assert.Equal(DesignationWithdrawal.AlreadyMoving, Withdraw(Ledger(Designated(W1, new WorkLocationUnknown(WorkLostReason.IdMismatch)))));
        Assert.Same(reserved, WorkDesignations.Withdraw(reserved, W1, Now).Next); // 断ったら、記録は変えない
    }

    [Fact]
    public void 入庫したローダーの設定がなければ指定は例外にする()
    {
        var current = Ledger(Awaiting(W1));
        var noLoaders = Settings() with { Loaders = new Dictionary<LoaderSerialNumber, LoaderWorkSetting>() };

        Assert.Throws<InvalidOperationException>(() => WorkDesignations.Designate(current, W1, R1.Id, new WorkSizeId("12インチ"), WorkPriority.None, noLoaders, Now));
    }

    // ---- 入庫のもとが装置のワーク（上位が、装置の上にあると知らせた） ----

    [Fact]
    public void 上位が知らせた装置の上のワークは装置の出す形で加工中として記録し入庫のもとを装置にする()
    {
        var current = Ledger(Awaiting(W2));

        var decision = WorkEntries.FoundOnDevice(current, Fr1, W1, new DeviceWorkSetting(Fr1, WorkForm.Bare, WorkForm.Framed, 1), Now);

        Assert.Equal(FoundOnDeviceResult.Recorded, decision.Result);
        var found = new WorkRecord(new WorkNumber(1), W1, WorkForm.Framed, new OnDevice(Fr1, DeviceWorkPhase.Processing), WorkEntrySource.Device(Fr1), Now, Now, new AwaitingDesignation());
        Assert.Equal([found, Awaiting(W2)], decision.Next.Works);
        Assert.Equal(1, decision.Next.LastWorkNumber);
        Assert.Equal([new LedgerWrite.SaveWork(found), new LedgerWrite.SaveWorkNumber(1)], decision.Writes);
        Assert.Empty(decision.Notices);
    }

    [Fact]
    public void 同じIDのワークがあれば上位が知らせた装置の上のワークを記録しない()
    {
        var current = Ledger(Awaiting(W1));

        var decision = WorkEntries.FoundOnDevice(current, Fr1, W1, new DeviceWorkSetting(Fr1, WorkForm.Bare, WorkForm.Framed, 1), Now);

        Assert.Equal(FoundOnDeviceResult.AlreadyRegistered, decision.Result);
        Assert.Same(current, decision.Next);
        Assert.Empty(decision.Writes);
    }

    // ---- 上位が、ローダーの上にあると知らせたワーク（置ける数を見ない） ----

    [Fact]
    public void 上位が知らせたローダーの上のワークは入庫する形で記録し置ける数を超えても知らせない()
    {
        // LD0001 の置ける数は 1。もう1個ある
        var current = Ledger(Awaiting(W2));

        var decision = WorkEntries.FoundOnLoader(current, Ld1, W1, new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 1), Now);

        Assert.Equal(FoundOnLoaderResult.Recorded, decision.Result);
        var found = new WorkRecord(new WorkNumber(1), W1, WorkForm.Bare, new OnLoader(Ld1), WorkEntrySource.Loader(Ld1), Now, Now, new AwaitingDesignation());
        Assert.Equal([found, Awaiting(W2)], decision.Next.Works);
        Assert.Equal(1, decision.Next.LastWorkNumber);
        Assert.Equal([new LedgerWrite.SaveWork(found), new LedgerWrite.SaveWorkNumber(1)], decision.Writes);
        Assert.Empty(decision.Notices);
    }

    [Fact]
    public void 同じIDのワークがあれば上位が知らせたローダーの上のワークを記録せず仮のIDも付けない()
    {
        var current = Ledger(Awaiting(W1));

        var decision = WorkEntries.FoundOnLoader(current, Ld1, W1, new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 1), Now);

        Assert.Equal(FoundOnLoaderResult.AlreadyRegistered, decision.Result);
        Assert.Same(current, decision.Next);
        Assert.Empty(decision.Writes);
        Assert.Empty(decision.Notices);
    }

    [Fact]
    public void 入庫のもとが装置のワークは出庫先が決まらないので指定を断る()
    {
        var current = Ledger(Awaiting(W1) with { Location = new OnDevice(Fr1, DeviceWorkPhase.Processing), EntrySource = WorkEntrySource.Device(Fr1) });

        var decision = WorkDesignations.Designate(current, W1, R1.Id, new WorkSizeId("12インチ"), WorkPriority.None, Settings(), Now);

        Assert.Equal(DesignationResult.EntrySourceNotLoader, decision.Result);
        Assert.Same(current, decision.Next);
        Assert.Empty(decision.Writes);
    }

    [Fact]
    public void すべての工程が終わったワークの運ぶ先は入庫したローダーで入庫のもとが装置なら推測で決めずに例外にする()
    {
        var fromLoader = Designated(W1, new OnDevice(Dc1, DeviceWorkPhase.Finished), completed: 2);
        var fromDevice = fromLoader with { EntrySource = WorkEntrySource.Device(Fr1) };

        Assert.Equal([WorkAcceptor.Loader(Ld1)], fromLoader.NextAcceptors());
        Assert.Throws<InvalidOperationException>(() => fromDevice.NextAcceptors());
        Assert.Empty((fromDevice with { Stage = new AwaitingDesignation() }).NextAcceptors()); // 指定がなければ、運ぶのを待っていない
    }

    [Fact]
    public void 入庫のもとが装置のワークはその装置の上にいるあいだだけその装置を使いローダーは使わない()
    {
        var onDevice = Awaiting(W1) with { Location = new OnDevice(Fr1, DeviceWorkPhase.Processing), EntrySource = WorkEntrySource.Device(Fr1) };
        var moved = onDevice with { Location = new OnDevice(Dc1, DeviceWorkPhase.Processing) };

        var plans = WorkUsageCounting.PresentAndPlanned;
        Assert.True(AcceptorKind.Of(WorkAcceptor.Device(Fr1)).IsUsedBy(onDevice, null, plans));
        Assert.False(AcceptorKind.Of(WorkAcceptor.Device(Fr1)).IsUsedBy(moved, null, plans));
        Assert.False(AcceptorKind.Of(WorkAcceptor.Loader(Ld1)).IsUsedBy(onDevice, null, plans));
        Assert.True(AcceptorKind.Of(WorkAcceptor.Loader(Ld1)).IsUsedBy(Awaiting(W1) with { Location = new InAgv(new TransportId(1)) }, null, plans)); // ローダーから入庫したワークは、戻る予定
    }

    [Fact]
    public void 今あると運んでいる途中だけの数え方では戻る予定のローダーと行く予定の装置を数えない()
    {
        var presence = WorkUsageCounting.PresentAndOnTheWay(() => []);
        var plans = WorkUsageCounting.PresentAndPlanned;
        var onFr1 = Designated(W1, new OnDevice(Fr1, DeviceWorkPhase.Processing)); // LD0001 から入庫。レシピ R1 の次は DC0001
        var loader = AcceptorKind.Of(WorkAcceptor.Loader(Ld1));
        var fr1 = AcceptorKind.Of(WorkAcceptor.Device(Fr1));
        var dc1 = AcceptorKind.Of(WorkAcceptor.Device(Dc1));

        Assert.True(fr1.IsUsedBy(onFr1, null, presence)); // 今ある
        Assert.False(loader.IsUsedBy(onFr1, null, presence)); // 戻る予定
        Assert.False(dc1.IsUsedBy(onFr1, null, presence)); // 行く予定
        Assert.True(loader.IsUsedBy(Awaiting(W1), null, presence)); // ローダーの上に今ある
        Assert.True(dc1.IsUsedBy(onFr1, WorkAcceptor.Device(Dc1), presence)); // 予約した運ぶ先（運んでいる途中）

        // 予定も数える数え方（このシステムが運ぶ先を決めるとき）では、どれも使っている
        Assert.True(loader.IsUsedBy(onFr1, null, plans));
        Assert.True(dc1.IsUsedBy(onFr1, null, plans));
    }

    [Fact]
    public void 今あると運んでいる途中だけの数え方では組み立てが渡した運んでいる途中の搬送先も使っていると数える()
    {
        List<WorkAcceptor> onTheWayTo = [WorkAcceptor.Device(Dc1)];
        var presence = WorkUsageCounting.PresentAndOnTheWay(() => onTheWayTo);
        var ledger = Ledger(Awaiting(W1) with { Location = new InAgv(new TransportId(1)) });

        Assert.True(ledger.Uses(WorkAcceptor.Device(Dc1), presence));
        Assert.False(ledger.Uses(WorkAcceptor.Device(Fr1), presence));
        Assert.False(ledger.Uses(WorkAcceptor.Loader(Ld1), presence));
        Assert.True(ledger.Uses(WorkAcceptor.Loader(Ld1), WorkUsageCounting.PresentAndPlanned));
        Assert.False(ledger.Uses(WorkAcceptor.Device(Dc1), WorkUsageCounting.PresentAndPlanned)); // 予定も数える数え方では、組み立ての搬送先は見ない（予約で数える）
    }

    [Fact]
    public void 優先度は指定が済んだワークだけ変える()
    {
        var current = Ledger(Awaiting(W1), Designated(W2, new OnLoader(Ld1)));

        var changed = WorkDesignations.ChangePriority(current, W2, WorkPriority.Rank(1));

        Assert.Equal(WorkChangeResult.Saved, changed.Result);
        Assert.Equal(WorkPriority.Rank(1), ((WorkDesignated)changed.Next.Works.Single(w => w.Id == W2).Stage).Priority);
        Assert.Equal([new LedgerNotice.WaitingChanged("work:W-2")], changed.Notices);
        Assert.Equal(WorkChangeResult.NotDesignated, WorkDesignations.ChangePriority(current, W1, WorkPriority.Rank(1)).Result);
        Assert.Equal(WorkChangeResult.NotFound, WorkDesignations.ChangePriority(current, new WorkId("W-9"), WorkPriority.Rank(1)).Result);
    }

    [Fact]
    public void 仮のIDを本当のIDに直すと予約も付け替える()
    {
        var temporary = new WorkId("TMP-000001");
        var current = Ledger(Designated(temporary, new OnLoader(Ld1)) with { Origin = WorkIdOrigin.Temporary }, Designated(W2, new OnLoader(Ld1))) with
        {
            Reservations = [new WorkReservation(temporary, WorkAcceptor.Device(Fr1))],
        };

        var renamed = WorkDesignations.ReplaceTemporaryId(current, temporary, W1);

        Assert.Equal(WorkChangeResult.Saved, renamed.Result);
        var record = renamed.Next.Works.Single(w => w.Id == W1);
        Assert.Equal(WorkIdOrigin.Read, record.Origin);
        Assert.Equal([new WorkReservation(W1, WorkAcceptor.Device(Fr1))], renamed.Next.Reservations);
        Assert.Equal([new LedgerWrite.RenameWork(temporary, record)], renamed.Writes);
        Assert.Equal([new LedgerNotice.Renamed(record.Number, temporary, W1), new LedgerNotice.WaitingChanged("work:W-1")], renamed.Notices); // ID を直したことも知らせる（上位への報告のもと）
        Assert.Equal(WorkChangeResult.AlreadyRegistered, WorkDesignations.ReplaceTemporaryId(current, temporary, W2).Result);
        Assert.Equal(WorkChangeResult.NotTemporary, WorkDesignations.ReplaceTemporaryId(current, W2, W1).Result);
        Assert.Equal(WorkChangeResult.NotFound, WorkDesignations.ReplaceTemporaryId(current, new WorkId("TMP-000009"), W1).Result);
    }

    // ---- 手直し ----

    [Fact]
    public void 所在を直すと形と終わった工程と待ち始めた時刻を変え予約を解く()
    {
        var current = Ledger(Designated(W1, new WorkLocationUnknown(WorkLostReason.IdMismatch))) with
        {
            Reservations = [new WorkReservation(W1, WorkAcceptor.Device(Dc1))],
        };

        var decision = WorkCorrections.Correct(current, W1, new OnDevice(Fr1, DeviceWorkPhase.Finished), 1, Settings(), Now);

        Assert.Equal(LocationCorrectionResult.Corrected, decision.Result);
        var corrected = Assert.Single(decision.Next.Works);
        Assert.Equal((WorkForm.Framed, (WorkLocation)new OnDevice(Fr1, DeviceWorkPhase.Finished), 1, Now), (corrected.Form, corrected.Location, ((WorkDesignated)corrected.Stage).CompletedSteps, corrected.WaitingSince));
        Assert.Empty(decision.Next.Reservations);
        Assert.Equal([new LedgerWrite.SaveWork(corrected)], decision.Writes);
        Assert.Equal([new LedgerNotice.WaitingChanged("work:W-1")], decision.Notices);
    }

    [Fact]
    public void 直せない手直しは記録を変えず知らせない()
    {
        var current = Ledger(Designated(W1, new OnLoader(Ld1)));

        var decision = WorkCorrections.Correct(current, W1, new OnLoader(Ld1), 0, Settings(), Now);

        Assert.Equal(LocationCorrectionResult.NotAbnormal, decision.Result);
        Assert.Same(current, decision.Next);
        Assert.Empty(decision.Writes);
        Assert.Empty(decision.Notices);
    }

    // ---- 手直し（上位の頼みで運ぶワーク。レシピを持たない） ----

    private static WorkRecord Lost(WorkId id, WorkLocation location) => Awaiting(id) with { Location = location };

    [Theory]
    [InlineData("不明", "loader", WorkForm.Bare)] // ローダーの上なら、入庫する形（次に運ぶときの、搬送元の形）
    [InlineData("AGV", "loader", WorkForm.Bare)]
    [InlineData("不明", "device", WorkForm.Framed)] // 装置の上なら、出す形。加工の段階は知らないので、加工中にする
    [InlineData("FR0001/NeedsCheck", "device", WorkForm.Framed)]
    public void レシピを持たないワークも異常なら所在だけを直せる(string from, string to, WorkForm form)
    {
        var current = Ledger(Lost(W1, Place(from))) with { Reservations = [new WorkReservation(W1, WorkAcceptor.Device(Dc1))] };
        var place = to == "loader" ? WorkAcceptor.Loader(Ld1) : WorkAcceptor.Device(Fr1);
        WorkLocation expected = to == "loader" ? new OnLoader(Ld1) : new OnDevice(Fr1, DeviceWorkPhase.Processing);

        var decision = WorkCorrections.CorrectPlace(current, W1, place, Settings(), Now);

        Assert.Equal(LocationCorrectionResult.Corrected, decision.Result);
        var corrected = Assert.Single(decision.Next.Works);
        Assert.Equal((form, expected, Now), (corrected.Form, corrected.Location, corrected.WaitingSince));
        Assert.IsType<AwaitingDesignation>(corrected.Stage); // 進み具合（レシピ、終わった工程）は、持たせない
        Assert.Empty(decision.Next.Reservations);
        Assert.Equal([new LedgerWrite.SaveWork(corrected)], decision.Writes);
        Assert.Equal([new LedgerNotice.WaitingChanged("work:W-1")], decision.Notices);
    }

    [Fact]
    public void レシピを持つワークの所在だけを直しても進み具合は変えない()
    {
        var current = Ledger(Designated(W1, new WorkLocationUnknown(WorkLostReason.TransferInterrupted), completed: 1));

        var decision = WorkCorrections.CorrectPlace(current, W1, WorkAcceptor.Device(Dc1), Settings(), Now);

        Assert.Equal(LocationCorrectionResult.Corrected, decision.Result);
        Assert.Equal(1, ((WorkDesignated)Assert.Single(decision.Next.Works).Stage).CompletedSteps);
    }

    [Fact]
    public void 所在だけの手直しも異常でないワークと設定のない相手とないワークは断って記録を変えない()
    {
        var current = Ledger(Lost(W1, new OnLoader(Ld1)), Lost(W2, new WorkLocationUnknown(WorkLostReason.IdMismatch)));

        var notAbnormal = WorkCorrections.CorrectPlace(current, W1, WorkAcceptor.Device(Fr1), Settings(), Now);
        var noLoader = WorkCorrections.CorrectPlace(current, W2, WorkAcceptor.Loader(new LoaderSerialNumber("LD0009")), Settings(), Now);
        var noDevice = WorkCorrections.CorrectPlace(current, W2, WorkAcceptor.Device(new DeviceSerialNumber("FR0009")), Settings(), Now);
        var missing = WorkCorrections.CorrectPlace(current, new WorkId("W-9"), WorkAcceptor.Loader(Ld1), Settings(), Now);

        Assert.Equal(LocationCorrectionResult.NotAbnormal, notAbnormal.Result);
        Assert.Equal(LocationCorrectionResult.PlaceNotConfigured, noLoader.Result);
        Assert.Equal(LocationCorrectionResult.PlaceNotConfigured, noDevice.Result);
        Assert.Equal(LocationCorrectionResult.WorkNotFound, missing.Result);
        Assert.All([notAbnormal, noLoader, noDevice, missing], decision =>
        {
            Assert.Same(current, decision.Next);
            Assert.Empty(decision.Writes);
            Assert.Empty(decision.Notices);
        });
    }

    // ---- 知らせと予約 ----

    [Fact]
    public void 受け入れできるはまだ使っていない同じ知らせがあれば1回とみなす()
    {
        var current = Ledger();

        var first = WorkSignals.RecordAcceptance(current, WorkAcceptor.Loader(Ld1), Now);
        var again = WorkSignals.RecordAcceptance(first.Next, WorkAcceptor.Loader(Ld1), Now.AddMinutes(1));

        Assert.Equal(SignalResult.Recorded, first.Result);
        Assert.Equal([new AcceptanceSignal(WorkAcceptor.Loader(Ld1), Now)], first.Next.Acceptances);
        Assert.Equal([new LedgerWrite.SaveAcceptance(new AcceptanceSignal(WorkAcceptor.Loader(Ld1), Now))], first.Writes);
        Assert.Equal([new LedgerNotice.WaitingChanged("loader:LD0001")], first.Notices);
        Assert.Equal(SignalResult.AlreadyRecorded, again.Result);
        Assert.Same(first.Next, again.Next);
        Assert.Empty(again.Notices);
    }

    [Fact]
    public void 装置の上のワークと予約した数が持てる数以上なのに受け入れできるが届いたら覚えて食い違いも知らせる()
    {
        var current = Ledger(Designated(W1, new OnDevice(Fr1, DeviceWorkPhase.Processing)), Designated(W2, new OnLoader(Ld1)));

        var over = WorkSignals.RecordDeviceAcceptance(current, Fr1, capacity: 1, Now);
        var room = WorkSignals.RecordDeviceAcceptance(current, Fr1, capacity: 2, Now);
        var withReservation = WorkSignals.RecordDeviceAcceptance(current with { Reservations = [new WorkReservation(W2, WorkAcceptor.Device(Fr1))] }, Fr1, capacity: 2, Now);

        Assert.Equal(SignalResult.Recorded, over.Result);
        Assert.Equal([new LedgerNotice.WaitingChanged("device:FR0001"), new LedgerNotice.OverCapacity(Fr1, 1, 1)], over.Notices);
        Assert.Equal([new LedgerNotice.WaitingChanged("device:FR0001")], room.Notices);
        Assert.Equal(new LedgerNotice.OverCapacity(Fr1, 2, 2), withReservation.Notices[^1]);
    }

    [Fact]
    public void 加工が終わったら工程を1つ進め形を出す形にし待ち始めた時刻を知らせの時刻にする()
    {
        var current = Ledger(Designated(W1, new OnDevice(Fr1, DeviceWorkPhase.Processing)));

        var decision = WorkSignals.FinishProcessing(current, Fr1, W1, Settings().Devices, Now);

        Assert.Equal(ProcessingFinishedResult.Recorded, decision.Result);
        var finished = Assert.Single(decision.Next.Works);
        Assert.Equal((WorkForm.Framed, (WorkLocation)new OnDevice(Fr1, DeviceWorkPhase.Finished), 1, Now), (finished.Form, finished.Location, ((WorkDesignated)finished.Stage).CompletedSteps, finished.WaitingSince));
        Assert.Equal([new LedgerWrite.SaveWork(finished)], decision.Writes);
        Assert.Equal([new LedgerNotice.WaitingChanged("device:FR0001")], decision.Notices);
    }

    [Fact]
    public void 加工が終わったはないワーク装置にないワーク終わったワーク設定のない装置なら記録を変えない()
    {
        var current = Ledger(Designated(W1, new OnDevice(Fr1, DeviceWorkPhase.Processing)), Designated(W2, new OnDevice(Dc1, DeviceWorkPhase.Finished), 1));
        var devices = Settings().Devices;

        Assert.Equal(ProcessingFinishedResult.WorkNotFound, WorkSignals.FinishProcessing(current, Fr1, new WorkId("W-9"), devices, Now).Result);
        Assert.Equal(ProcessingFinishedResult.WorkNotOnDevice, WorkSignals.FinishProcessing(current, Dc1, W1, devices, Now).Result);
        Assert.Equal(ProcessingFinishedResult.AlreadyFinished, WorkSignals.FinishProcessing(current, Dc1, W2, devices, Now).Result);
        var noSetting = WorkSignals.FinishProcessing(current, Fr1, W1, new Dictionary<DeviceSerialNumber, DeviceWorkSetting>(), Now);
        Assert.Equal(ProcessingFinishedResult.DeviceNotHandlingWorks, noSetting.Result);
        Assert.Same(current, noSetting.Next);
        Assert.Empty(noSetting.Writes);
    }

    [Fact]
    public void 予約は運ぶのを待っているワークを運ぶ先のまだ使っていない知らせにだけ付ける()
    {
        var current = Ledger(Designated(W1, new OnLoader(Ld1)), Designated(W2, new OnDevice(Fr1, DeviceWorkPhase.Processing))) with
        {
            Acceptances = [new AcceptanceSignal(WorkAcceptor.Device(Fr1), Start)],
        };

        var reserved = WorkSignals.Reserve(current, W1, WorkAcceptor.Device(Fr1));

        Assert.Equal(ReservationResult.Reserved, reserved.Result);
        Assert.Equal([new WorkReservation(W1, WorkAcceptor.Device(Fr1))], reserved.Next.Reservations);
        Assert.Empty(reserved.Writes); // 予約は DB に残さない
        Assert.Empty(reserved.Notices); // 予約は、頼む側がしたことなので知らせない
        Assert.Equal(ReservationResult.WorkNotWaiting, WorkSignals.Reserve(reserved.Next, W1, WorkAcceptor.Device(Fr1)).Result);
        Assert.Equal(ReservationResult.WorkNotWaiting, WorkSignals.Reserve(current, W2, WorkAcceptor.Device(Dc1)).Result);
        Assert.Equal(ReservationResult.NotNextDestination, WorkSignals.Reserve(current, W1, WorkAcceptor.Device(Dc1)).Result);
        var taken = current with { Works = [.. current.Works, Designated(new WorkId("W-3"), new OnLoader(Ld1))], Reservations = [new WorkReservation(new WorkId("W-3"), WorkAcceptor.Device(Fr1))] };
        Assert.Equal(ReservationResult.AcceptanceNotOpen, WorkSignals.Reserve(taken, W1, WorkAcceptor.Device(Fr1)).Result);
    }

    [Fact]
    public void 予約を解いたときだけ知らせる()
    {
        var current = Ledger(Designated(W1, new OnLoader(Ld1))) with { Reservations = [new WorkReservation(W1, WorkAcceptor.Device(Fr1))] };

        var released = WorkSignals.Release(current, W1);
        var nothing = WorkSignals.Release(released.Next, W1);

        Assert.Empty(released.Next.Reservations);
        Assert.Equal([new LedgerNotice.WaitingChanged("work:W-1")], released.Notices);
        Assert.Empty(nothing.Notices);
    }

    // ---- 受け渡しで所在を変える ----

    [Theory]
    [InlineData("LD0001", "Load", "loader", null)]
    [InlineData("FR0001/Finished", "Load", "device", null)]
    [InlineData("FR0001/Processing", "Load", "device", WorkTransferRefusal.WorkNotThere)]
    [InlineData("LD0001", "Load", "device", WorkTransferRefusal.WorkNotThere)]
    [InlineData("AGV", "Unload", "device", null)] // 搬送 1 で積んだ
    [InlineData("AGV", "Load", "device", WorkTransferRefusal.WorkNotThere)]
    [InlineData("LD0001", "Unload", "loader", WorkTransferRefusal.WorkNotThere)]
    public void 受け渡しの許可はワークが受け渡しの相手のところにあるときだけ出してよい(string location, string side, string partner, WorkTransferRefusal? expected)
    {
        var current = Ledger(Designated(W1, Place(location)));
        var acceptor = partner == "device" ? WorkAcceptor.Device(Fr1) : WorkAcceptor.Loader(Ld1);

        Assert.Equal(expected, WorkMovements.CheckTransfer(current, W1, new TransportId(1), Enum.Parse<TransferSide>(side), acceptor));
    }

    [Fact]
    public void ほかの搬送で積んだワークとないワークには許可を出さない()
    {
        var current = Ledger(Designated(W1, new InAgv(new TransportId(2))));

        Assert.Equal(WorkTransferRefusal.WorkNotThere, WorkMovements.CheckTransfer(current, W1, new TransportId(1), TransferSide.Unload, WorkAcceptor.Device(Fr1)));
        Assert.Equal(WorkTransferRefusal.WorkNotFound, WorkMovements.CheckTransfer(current, W2, new TransportId(1), TransferSide.Unload, WorkAcceptor.Device(Fr1)));
    }

    [Fact]
    public void 降ろしたら相手の種類の所在にし予約した知らせを使い切る()
    {
        var current = Ledger(Designated(W1, new InAgv(new TransportId(1)))) with
        {
            Acceptances = [new AcceptanceSignal(WorkAcceptor.Device(Fr1), Start)],
            Reservations = [new WorkReservation(W1, WorkAcceptor.Device(Fr1))],
        };

        var decision = WorkMovements.Unloaded(current, W1, WorkAcceptor.Device(Fr1));

        var moved = Assert.Single(decision.Next.Works);
        Assert.Equal(new OnDevice(Fr1, DeviceWorkPhase.Processing), moved.Location);
        Assert.Empty(decision.Next.Acceptances);
        Assert.Empty(decision.Next.Reservations);
        Assert.Equal([new LedgerWrite.SaveWork(moved), new LedgerWrite.DeleteAcceptance(WorkAcceptor.Device(Fr1))], decision.Writes);
        Assert.Empty(decision.Notices);
    }

    [Fact]
    public void 積んだら予約は残しAGVの中にする()
    {
        var current = Ledger(Designated(W1, new OnLoader(Ld1))) with { Reservations = [new WorkReservation(W1, WorkAcceptor.Device(Fr1))] };

        var decision = WorkMovements.Loaded(current, W1, new TransportId(4));

        Assert.Equal(new InAgv(new TransportId(4)), Assert.Single(decision.Next.Works).Location);
        Assert.Equal(current.Reservations, decision.Next.Reservations);
        Assert.Empty(WorkMovements.Loaded(current, W2, new TransportId(4)).Writes); // ないワークは何もしない
    }

    [Fact]
    public void 上位の頼みで積んだ形は設定がなければ推測せず今のままにする()
    {
        var current = Ledger(Designated(W1, new OnDevice(Fr1, DeviceWorkPhase.Processing)));
        var none = new Dictionary<DeviceSerialNumber, DeviceWorkSetting>();
        var loaders = new Dictionary<LoaderSerialNumber, LoaderWorkSetting>();

        var kept = WorkMovements.LoadedAsDirectedByHost(current, W1, new TransportId(4), WorkAcceptor.Device(Fr1), none, loaders);
        var followed = WorkMovements.LoadedAsDirectedByHost(
            current, W1, new TransportId(4), WorkAcceptor.Device(Fr1), new Dictionary<DeviceSerialNumber, DeviceWorkSetting> { [Fr1] = new(Fr1, WorkForm.Bare, WorkForm.Framed, 1) }, loaders);

        Assert.Equal(current.Works[0] with { Location = new InAgv(new TransportId(4)) }, Assert.Single(kept.Next.Works));
        Assert.Equal(WorkForm.Framed, Assert.Single(followed.Next.Works).Form);
        Assert.Equal([new LedgerWrite.SaveWork(followed.Next.Works[0])], followed.Writes);
    }

    [Fact]
    public void 所在不明にすると予約を解き待っているワークが変わったと知らせる()
    {
        var current = Ledger(Designated(W1, new InAgv(new TransportId(1)))) with { Reservations = [new WorkReservation(W1, WorkAcceptor.Device(Fr1))] };

        var lost = WorkMovements.MarkLost(current, W1, WorkLostReason.TransferInterrupted);

        Assert.True(lost.Result);
        Assert.Equal(new WorkLocationUnknown(WorkLostReason.TransferInterrupted), Assert.Single(lost.Next.Works).Location);
        Assert.Empty(lost.Next.Reservations);
        Assert.Equal([new LedgerNotice.WaitingChanged("work:W-1")], lost.Notices);
    }

    [Fact]
    public void 受け渡しの途中の取りやめは所在不明にして所在不明にしたことも一回だけ知らせる()
    {
        var current = Ledger(Designated(W1, new OnLoader(Ld1))) with { Reservations = [new WorkReservation(W1, WorkAcceptor.Device(Fr1))] };

        var lost = WorkMovements.InterruptTransfer(current, W1, new TransportId(4));

        Assert.True(lost.Result);
        Assert.Equal(new WorkLocationUnknown(WorkLostReason.TransferInterrupted), Assert.Single(lost.Next.Works).Location);
        Assert.Empty(lost.Next.Reservations);
        Assert.Equal(
            [new LedgerNotice.WaitingChanged("work:W-1"), new LedgerNotice.Lost(W1, WorkLostReason.TransferInterrupted) { Correlation = "transport:4" }],
            lost.Notices);
        Assert.Empty(WorkMovements.InterruptTransfer(current, W2, new TransportId(4)).Notices); // ないワークは知らせない
    }

    [Fact]
    public void 所在不明にしたことの知らせはふつうワークの流れで知らせる()
    {
        Assert.Equal("work:W-1", new LedgerNotice.Lost(W1, WorkLostReason.RestartedOnAgv).Correlation);
    }

    [Fact]
    public void 所在不明にするワークがなければ何もせず知らせない()
    {
        var current = Ledger(Designated(W1, new InAgv(new TransportId(1)))) with { Reservations = [new WorkReservation(W1, WorkAcceptor.Device(Fr1))] };

        var missing = WorkMovements.MarkLost(current, W2, WorkLostReason.TransferInterrupted);

        Assert.False(missing.Result);
        Assert.Same(current, missing.Next);
        Assert.Empty(missing.Writes);
        Assert.Empty(missing.Notices);
    }

    [Theory]
    [InlineData("FR0001/Processing", "FR0001/NeedsCheck", "FR0001/Processing")]
    [InlineData("FR0001/Finished", "FR0001/Finished", "FR0001/Finished")] // 加工中でない・要確認でないなら、所在はそのまま（保存はする）
    [InlineData("FR0001/NeedsCheck", "FR0001/NeedsCheck", "FR0001/Processing")]
    [InlineData("DC0001/Processing", "DC0001/Processing", "DC0001/Processing")] // ほかの装置の上なら、そのまま
    public void 加工のリクエストの結果で装置の上の段階を変える(string current, string afterRefused, string afterAccepted)
    {
        var ledger = Ledger(Designated(W1, Place(current)));

        var refused = WorkMovements.MarkProcessingNeedsCheck(ledger, W1, Fr1);
        var accepted = WorkMovements.MarkProcessing(ledger, W1, Fr1);

        Assert.Equal(Place(afterRefused), Assert.Single(refused.Next.Works).Location);
        Assert.Equal(Place(afterAccepted), Assert.Single(accepted.Next.Works).Location);
        Assert.IsType<LedgerWrite.SaveWork>(Assert.Single(refused.Writes));
        Assert.Empty(refused.Notices);
    }

    [Fact]
    public void 加工のリクエストに使うデバイスデータの名前は今の工程のその装置のもの()
    {
        var current = Ledger(Designated(W1, new OnDevice(Fr1, DeviceWorkPhase.Processing)), Designated(W2, new OnDevice(Dc1, DeviceWorkPhase.Processing), 2), Awaiting(new WorkId("W-3")));

        Assert.Equal(new DeviceDataName("d-1"), WorkMovements.DeviceDataFor(current, W1, Fr1));
        Assert.Null(WorkMovements.DeviceDataFor(current, W1, Dc1)); // 今の工程にない
        Assert.Null(WorkMovements.DeviceDataFor(current, W2, Dc1)); // すべて終わった
        Assert.Null(WorkMovements.DeviceDataFor(current, new WorkId("W-3"), Fr1)); // 指定を待っている
        Assert.Null(WorkMovements.DeviceDataFor(current, new WorkId("W-9"), Fr1));
    }
}
