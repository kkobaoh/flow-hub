using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// ワークのコネクテッド：装置とローダーの知らせの覚え（<see cref="HostEquipmentBook"/>）と、頼みを待たせるか運ぶかの判断（<see cref="HostHoldRules"/>）。
/// 副作用のない計算なので、表で確かめる（docs/domain/host-link.md「コネクテッドの中身」）。
/// </summary>
public class HostHoldRulesTests
{
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Fr1 = new("FR0001");
    private static readonly DeviceSerialNumber Dc1 = new("DC0001");
    private static readonly WorkId W1 = new("W-1");
    private static readonly WorkId W2 = new("W-2");
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

    /// <summary>待たせる期限（頼みを受けた時刻から 30 分）。</summary>
    private static readonly TimeSpan Limit = TimeSpan.FromMinutes(30);

    private static WorkAcceptor Loader => WorkAcceptor.Loader(Ld1);

    private static WorkAcceptor Device(DeviceSerialNumber device) => WorkAcceptor.Device(device);

    /// <summary>待たせている頼み（まだ配車へ頼んでいない）。</summary>
    private static HostCommand Held(
        string command, WorkId work, WorkAcceptor source, WorkAcceptor destination, TransportPriority? priority = null, DateTimeOffset? neededBy = null, DateTimeOffset? acceptedAt = null)
    {
        var plan = new HostTransportPlan(
            false,
            source,
            new HostTransferPlace(new PanelId("S"), "source"),
            new HostTransferPlace(new PanelId("D"), "destination"),
            WorkForm.Bare,
            new CarrierTypeId("bare-carrier"),
            priority ?? TransportPriority.Unranked,
            neededBy ?? Now,
            HostWaitingReason.NotWaiting);
        return new HostCommand(
            new HostWorkTransportRequest(new HostCommandId(command), work, destination), new WorkNumber(1), source, new HostDispatch.Held(plan), new HostRequestAccepted(HostWaitingReason.NotWaiting), acceptedAt ?? Now);
    }

    private static HostEquipmentBook Book(params HostHeardEquipment[] heard) => HostEquipmentBook.Of(heard);

    /// <summary>「受け入れできる」も「加工が終わった」も、受けたことのある相手。</summary>
    private static HostHeardEquipment Heard(WorkAcceptor place, bool accepting, params WorkId[] works) => Heard(place, HostHeardSignals.Both, accepting, works);

    private static HostHeardEquipment Heard(WorkAcceptor place, HostHeardSignals signals, bool accepting, params WorkId[] works) =>
        new(place, signals, accepting ? HostAcceptance.OpenSince(Now) : HostAcceptance.NotOpen, works);

    private static (string Command, string Decision)[] Summary(IEnumerable<HostHoldDecision> decisions) =>
    [
        .. decisions.Select(d => (d.Command.Request.Command.Value, d switch
        {
            HostHoldDecision.Release { TakesAcceptance: true } => "release+acceptance",
            HostHoldDecision.Release => "release",
            HostHoldDecision.Wait { Reason: var reason } => reason.ToString(),
            _ => throw new InvalidOperationException(),
        })),
    ];

    // ---- 知らせの覚え ----

    [Fact]
    public void 受け入れできるの知らせは覚え重なって届いても1回とみなし時刻も変えない()
    {
        var first = HostEquipmentBook.Empty.RecordAccepting(Device(Fr1), Now);
        var again = first.Book.RecordAccepting(Device(Fr1), Now.AddMinutes(1));

        Assert.Equal(HostSignalResult.Recorded, first.Result);
        Assert.Equal(HostAcceptance.OpenSince(Now), Assert.Single(first.Writes).Acceptance);
        Assert.Equal(HostSignalResult.AlreadyRecorded, again.Result);
        Assert.Empty(again.Writes);
        Assert.True(again.Book.TryFind(Device(Fr1), out var heard));
        Assert.Equal(HostAcceptance.OpenSince(Now), heard.Acceptance);
        Assert.False(again.Book.TryFind(Device(Dc1), out _)); // 知らせを受けていない装置は、覚えにない
    }

    [Fact]
    public void 使い切った知らせのあとの受け入れできるは新しい知らせとして覚える()
    {
        var used = HostEquipmentBook.Empty.RecordAccepting(Device(Fr1), Now).Book.UseAcceptance(Device(Fr1));
        var next = used.Book.RecordAccepting(Device(Fr1), Now.AddMinutes(5));

        Assert.Equal(HostAcceptance.NotOpen, Assert.Single(used.Writes).Acceptance);
        Assert.Equal(HostSignalResult.Recorded, next.Result);
        Assert.Equal(HostAcceptance.OpenSince(Now.AddMinutes(5)), Assert.Single(next.Writes).Acceptance);
        Assert.Empty(used.Book.UseAcceptance(Device(Fr1)).Writes); // もう使い切ってあれば、何も変えない
        Assert.Empty(HostEquipmentBook.Empty.UseAcceptance(Device(Fr1)).Writes); // 知らせを受けていない相手も、何も変えない
    }

    [Fact]
    public void ワークの知らせは覚え重なって届いても変えず忘れたら消える()
    {
        var first = HostEquipmentBook.Empty.RecordWork(Device(Fr1), W1);
        var again = first.Book.RecordWork(Device(Fr1), W1);
        var second = again.Book.RecordWork(Device(Fr1), W2);
        var gone = second.Book.ForgetWork(Device(Fr1), W1);

        Assert.Equal((HostSignalResult.Recorded, HostSignalResult.AlreadyRecorded, HostSignalResult.Recorded), (first.Result, again.Result, second.Result));
        Assert.Empty(again.Writes);
        Assert.Equal([W1, W2], Assert.Single(second.Writes).Works);
        Assert.Equal([W2], Assert.Single(gone.Writes).Works);
        Assert.Empty(gone.Book.ForgetWork(Device(Fr1), W1).Writes); // 覚えていないワークは、何も変えない
        Assert.Empty(gone.Book.ForgetWork(Device(Dc1), W1).Writes); // 知らせを受けていない相手も、何も変えない
        Assert.True(gone.Book.TryFind(Device(Fr1), out var heard)); // ワークを忘れても、知らせを送る相手だということは覚えている
        Assert.Equal(HostAcceptance.NotOpen, heard.Acceptance);
    }

    [Fact]
    public void ワークの知らせを送る相手だということだけを覚えられる()
    {
        var heard = HostEquipmentBook.Empty.HearWork(Device(Fr1));
        var again = heard.Book.HearWork(Device(Fr1));

        Assert.Equal((HostHeardSignals.WorkOnly, HostAcceptance.NotOpen, 0), (Assert.Single(heard.Writes).Signals, Assert.Single(heard.Writes).Acceptance, Assert.Single(heard.Writes).Works.Count));
        Assert.Empty(again.Writes);
    }

    [Fact]
    public void 受けたことのある知らせは種類ごとに覚え使い切っても忘れても戻さない()
    {
        var accepting = HostEquipmentBook.Empty.RecordAccepting(Device(Fr1), Now);
        var finished = HostEquipmentBook.Empty.RecordWork(Device(Dc1), W1);

        // 受けた種類だけを「受けたことがある」にする
        Assert.Equal(HostHeardSignals.AcceptanceOnly, Assert.Single(accepting.Writes).Signals);
        Assert.Equal(HostHeardSignals.WorkOnly, Assert.Single(finished.Writes).Signals);

        // 知らせを使い切っても、ワークを忘れても、「受けたことがある」は戻さない
        Assert.Equal(HostHeardSignals.AcceptanceOnly, Assert.Single(accepting.Book.UseAcceptance(Device(Fr1)).Writes).Signals);
        Assert.Equal(HostHeardSignals.WorkOnly, Assert.Single(finished.Book.ForgetWork(Device(Dc1), W1).Writes).Signals);

        // もう片方の種類を受けたら、どちらも「受けたことがある」になる（中身を覚えないワークの知らせでも）
        Assert.Equal(HostHeardSignals.Both, Assert.Single(accepting.Book.RecordWork(Device(Fr1), W1).Writes).Signals);
        Assert.Equal(HostHeardSignals.Both, Assert.Single(accepting.Book.HearWork(Device(Fr1)).Writes).Signals);
        Assert.Equal(HostHeardSignals.Both, Assert.Single(finished.Book.RecordAccepting(Device(Dc1), Now).Writes).Signals);
    }

    [Fact]
    public void 受けたことのない種類の知らせを覚えている相手は作れない()
    {
        Assert.Throws<ArgumentException>(() => new HostHeardEquipment(Device(Fr1), HostHeardSignals.WorkOnly, HostAcceptance.OpenSince(Now), []));
        Assert.Throws<ArgumentException>(() => new HostHeardEquipment(Device(Fr1), HostHeardSignals.AcceptanceOnly, HostAcceptance.NotOpen, [W1]));
        Assert.Throws<ArgumentException>(() => HostDeviceCondition.Heard(HostHeardSignals.WorkOnly, true, [], []));
        Assert.Throws<ArgumentException>(() => HostDeviceCondition.Heard(HostHeardSignals.AcceptanceOnly, false, [], [W1]));
    }

    // ---- 待たせるか、運ぶか ----

    [Fact]
    public void 知らせを一度も受けていない装置へは待たせずに運ぶ()
    {
        var decisions = HostHoldRules.Decide([Held("C-1", W1, Loader, Device(Fr1)), Held("C-2", W2, Device(Dc1), Loader)], HostEquipmentBook.Empty, [], Now, Limit);

        Assert.Equal([("C-1", "release"), ("C-2", "release")], Summary(decisions));
    }

    [Fact]
    public void 搬送先の装置が受け入れできると知らせていなければ待たせ知らせがあれば知らせを押さえて運ぶ()
    {
        var command = Held("C-1", W1, Loader, Device(Fr1));

        Assert.Equal([("C-1", "DestinationNotAccepting")], Summary(HostHoldRules.Decide([command], Book(Heard(Device(Fr1), accepting: false)), [], Now, Limit)));
        Assert.Equal([("C-1", "release+acceptance")], Summary(HostHoldRules.Decide([command], Book(Heard(Device(Fr1), accepting: true)), [], Now, Limit)));

        // 知らせは、もう運ぶ途中の搬送が押さえている：次の知らせを待つ
        Assert.Equal([("C-1", "DestinationNotAccepting")], Summary(HostHoldRules.Decide([command], Book(Heard(Device(Fr1), accepting: true)), [Device(Fr1)], Now, Limit)));
    }

    [Fact]
    public void 搬送元の装置から加工が終わったが来ていなければ待たせ来ていれば運ぶ()
    {
        var command = Held("C-1", W1, Device(Fr1), Loader);

        Assert.Equal([("C-1", "SourceNotFinished")], Summary(HostHoldRules.Decide([command], Book(Heard(Device(Fr1), accepting: true)), [], Now, Limit)));
        Assert.Equal([("C-1", "SourceNotFinished")], Summary(HostHoldRules.Decide([command], Book(Heard(Device(Fr1), accepting: false, W2)), [], Now, Limit))); // ほかのワークの知らせ
        Assert.Equal([("C-1", "release")], Summary(HostHoldRules.Decide([command], Book(Heard(Device(Fr1), accepting: false, W1)), [], Now, Limit)));
    }

    /// <summary>
    /// 待たせるかは、知らせの種類ごとに見る：送ってくる種類の知らせだけを待つ（知らせがなければ、スタンダードと同じに動く）。
    /// FR0001 は搬送元（積む側。待つのは「加工が終わった」）、DC0001 は搬送先（降ろす側。待つのは「受け入れできる」）。どちらの知らせも、まだ来ていない。
    /// </summary>
    [Theory]
    [InlineData(HostHeardSignals.AcceptanceOnly, HostHeardSignals.AcceptanceOnly, "DestinationNotAccepting")] // 搬送元は「加工が終わった」を送らない：積む側は待たない
    [InlineData(HostHeardSignals.AcceptanceOnly, HostHeardSignals.WorkOnly, "release")] // どちらも、待つ種類の知らせを送らない
    [InlineData(HostHeardSignals.WorkOnly, HostHeardSignals.WorkOnly, "SourceNotFinished")] // 搬送先は「受け入れできる」を送らないが、搬送元の加工の終わりは待つ
    [InlineData(HostHeardSignals.WorkOnly, HostHeardSignals.AcceptanceOnly, "SourceNotFinished")]
    [InlineData(HostHeardSignals.Both, HostHeardSignals.Both, "SourceNotFinished")] // 両方送る装置は、今までどおり待つ
    [InlineData(HostHeardSignals.Both, HostHeardSignals.WorkOnly, "SourceNotFinished")]
    [InlineData(HostHeardSignals.AcceptanceOnly, HostHeardSignals.Both, "DestinationNotAccepting")]
    public void 受けたことのある種類の知らせだけを待つ(HostHeardSignals source, HostHeardSignals destination, string expected)
    {
        var command = Held("C-1", W1, Device(Fr1), Device(Dc1));
        var book = Book(Heard(Device(Fr1), source, accepting: false), Heard(Device(Dc1), destination, accepting: false));

        Assert.Equal([("C-1", expected)], Summary(HostHoldRules.Decide([command], book, [], Now, Limit)));
    }

    [Fact]
    public void 加工が終わったを一度も受けていない装置から積む頼みは待たせない()
    {
        // FR0001 は「受け入れできる」だけを送る装置
        var book = Book(Heard(Device(Fr1), HostHeardSignals.AcceptanceOnly, accepting: false));

        var decision = Assert.IsType<HostHoldDecision.Release>(Assert.Single(HostHoldRules.Decide([Held("C-1", W1, Device(Fr1), Loader)], book, [], Now, Limit)));

        Assert.Equal((false, HostReleaseBasis.SignalsReady), (decision.TakesAcceptance, decision.Basis)); // 期限を待たずに、すぐ運ぶ
    }

    [Fact]
    public void 受け入れできるを一度も受けていない装置へ運ぶ頼みは待たせず知らせも押さえない()
    {
        // FR0001 は「加工が終わった」だけを送る装置
        var book = Book(Heard(Device(Fr1), HostHeardSignals.WorkOnly, accepting: false, W2));

        var decision = Assert.IsType<HostHoldDecision.Release>(Assert.Single(HostHoldRules.Decide([Held("C-1", W1, Loader, Device(Fr1))], book, [], Now, Limit)));

        Assert.Equal((false, HostReleaseBasis.SignalsReady), (decision.TakesAcceptance, decision.Basis));
        Assert.Contains("FR0001", decision.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void ローダーが搬送元や搬送先のときはローダーの知らせがあっても待たせない()
    {
        var book = Book(Heard(Loader, accepting: false));

        var decisions = HostHoldRules.Decide([Held("C-1", W1, Loader, Device(Fr1)), Held("C-2", W2, Device(Dc1), Loader)], book, [], Now, Limit);

        Assert.Equal([("C-1", "release"), ("C-2", "release")], Summary(decisions));
    }

    [Fact]
    public void 搬送元も搬送先も待つなら搬送元のわけを先にし搬送先の知らせは押さえない()
    {
        var both = Held("C-1", W1, Device(Fr1), Device(Dc1));
        var other = Held("C-2", W2, Loader, Device(Dc1), acceptedAt: Now.AddMinutes(1));
        var book = Book(Heard(Device(Fr1), accepting: false), Heard(Device(Dc1), accepting: true));

        var decisions = HostHoldRules.Decide([both, other], book, [], Now, Limit);

        // C-1 は加工が終わるのを待つので、DC0001 の知らせは、あとから来た C-2 が使う
        Assert.Equal([("C-1", "SourceNotFinished"), ("C-2", "release+acceptance")], Summary(decisions));
    }

    [Fact]
    public void 同じ装置を待つ頼みが複数あれば優先度つぎに必要時刻つぎに受けた順で1つだけ運ぶ()
    {
        var late = Held("C-1", W1, Loader, Device(Fr1), neededBy: Now.AddMinutes(30), acceptedAt: Now);
        var early = Held("C-2", W1, Loader, Device(Fr1), neededBy: Now.AddMinutes(10), acceptedAt: Now.AddMinutes(1));
        var ranked = Held("C-3", W1, Loader, Device(Fr1), TransportPriority.Rank(2), Now.AddHours(1), Now.AddMinutes(2));
        var sameAsEarly = Held("C-4", W1, Loader, Device(Fr1), neededBy: Now.AddMinutes(10), acceptedAt: Now.AddMinutes(3));
        var book = Book(Heard(Device(Fr1), accepting: true));

        var all = HostHoldRules.Decide([late, early, ranked, sameAsEarly], book, [], Now, Limit);
        var unranked = HostHoldRules.Decide([late, sameAsEarly, early], book, [], Now, Limit);

        Assert.Equal(
            [("C-3", "release+acceptance"), ("C-2", "DestinationNotAccepting"), ("C-4", "DestinationNotAccepting"), ("C-1", "DestinationNotAccepting")],
            Summary(all));
        Assert.Equal([("C-2", "release+acceptance"), ("C-4", "DestinationNotAccepting"), ("C-1", "DestinationNotAccepting")], Summary(unranked));
    }

    [Fact]
    public void 判断にはわけを添える()
    {
        var book = Book(Heard(Device(Fr1), accepting: false), Heard(Device(Dc1), accepting: true));

        var decisions = HostHoldRules.Decide([Held("C-1", W1, Loader, Device(Fr1)), Held("C-2", W2, Loader, Device(Dc1))], book, [], Now, Limit);

        Assert.All(decisions, d => Assert.False(string.IsNullOrWhiteSpace(d.Why)));
        Assert.Contains("FR0001", decisions[0].Why, StringComparison.Ordinal);
        Assert.Contains("DC0001", decisions[1].Why, StringComparison.Ordinal);
    }

    [Fact]
    public void 待たせていない頼みは判断しない()
    {
        var requested = Held("C-1", W1, Loader, Device(Fr1)).Requested(new TransportId(1), holdsAcceptance: false);

        Assert.Throws<ArgumentException>(() => HostHoldRules.Decide([requested], HostEquipmentBook.Empty, [], Now, Limit));
    }

    // ---- 待たせる期限（頼みを受けた時刻から数える。過ぎたら、スタンダードと同じに運ぶ） ----

    private static (string Command, string Decision, HostReleaseBasis? Basis)[] SummaryWithBasis(IEnumerable<HostHoldDecision> decisions) =>
    [
        .. decisions.Select(d => (d.Command.Request.Command.Value, d switch
        {
            HostHoldDecision.Release { TakesAcceptance: true } => "release+acceptance",
            HostHoldDecision.Release => "release",
            HostHoldDecision.Wait { Reason: var reason } => reason.ToString(),
            _ => throw new InvalidOperationException(),
        }, d is HostHoldDecision.Release { Basis: var basis } ? basis : (HostReleaseBasis?)null)),
    ];

    [Fact]
    public void 搬送先の知らせを待つ頼みは期限の前は待ち期限ちょうどから知らせを押さえずに運ぶ()
    {
        var command = Held("C-1", W1, Loader, Device(Fr1), acceptedAt: Now);
        var book = Book(Heard(Device(Fr1), accepting: false));

        var before = HostHoldRules.Decide([command], book, [], Now + Limit - TimeSpan.FromSeconds(1), Limit);
        var at = HostHoldRules.Decide([command], book, [], Now + Limit, Limit);

        Assert.Equal([("C-1", "DestinationNotAccepting", null)], SummaryWithBasis(before));
        Assert.Equal([("C-1", "release", HostReleaseBasis.HoldLimitPassed)], SummaryWithBasis(at));
        Assert.Contains("期限", at[0].Why, StringComparison.Ordinal);
        Assert.Contains("FR0001", at[0].Why, StringComparison.Ordinal);
    }

    [Fact]
    public void 搬送元の加工の終わりを待つ頼みも期限を過ぎたら運び搬送先の知らせが空いていれば押さえる()
    {
        var toLoader = Held("C-1", W1, Device(Fr1), Loader, acceptedAt: Now);
        var toDevice = Held("C-2", W2, Device(Fr1), Device(Dc1), acceptedAt: Now);
        var notFinished = Heard(Device(Fr1), accepting: false);
        var late = Now + Limit + TimeSpan.FromMinutes(1);

        Assert.Equal([("C-1", "release", HostReleaseBasis.HoldLimitPassed)], SummaryWithBasis(HostHoldRules.Decide([toLoader], Book(notFinished), [], late, Limit)));
        Assert.Equal(
            [("C-2", "release+acceptance", HostReleaseBasis.HoldLimitPassed)],
            SummaryWithBasis(HostHoldRules.Decide([toDevice], Book(notFinished, Heard(Device(Dc1), accepting: true)), [], late, Limit)));
        Assert.Equal(
            [("C-2", "release", HostReleaseBasis.HoldLimitPassed)],
            SummaryWithBasis(HostHoldRules.Decide([toDevice], Book(notFinished, Heard(Device(Dc1), accepting: false)), [], late, Limit)));
    }

    [Fact]
    public void 期限を過ぎた頼みはほかの搬送が押さえた知らせを使わずに運び期限の前の頼みは待ち続ける()
    {
        // どちらも FR0001 へ。知らせは、運ぶ途中の搬送が押さえている。C-1 は期限を過ぎ、C-2 はまだ
        var overdue = Held("C-1", W1, Loader, Device(Fr1), acceptedAt: Now - Limit);
        var fresh = Held("C-2", W2, Loader, Device(Fr1), acceptedAt: Now);
        var book = Book(Heard(Device(Fr1), accepting: true));

        var decisions = HostHoldRules.Decide([fresh, overdue], book, [Device(Fr1)], Now, Limit);

        Assert.Equal(
            [("C-1", "release", HostReleaseBasis.HoldLimitPassed), ("C-2", "DestinationNotAccepting", null)],
            SummaryWithBasis(decisions));
    }

    [Fact]
    public void 知らせが来て運ぶ頼みは期限を過ぎていても知らせで運ぶ()
    {
        var command = Held("C-1", W1, Loader, Device(Fr1), acceptedAt: Now - Limit);

        var decisions = HostHoldRules.Decide([command], Book(Heard(Device(Fr1), accepting: true)), [], Now, Limit);

        Assert.Equal([("C-1", "release+acceptance", HostReleaseBasis.SignalsReady)], SummaryWithBasis(decisions));
    }

    [Fact]
    public void 次に期限が来る時刻は待たせている頼みのうち一番早く受けたものの期限で待たせていなければない()
    {
        var first = Held("C-1", W1, Loader, Device(Fr1), acceptedAt: Now.AddMinutes(5));
        var second = Held("C-2", W2, Loader, Device(Fr1), acceptedAt: Now.AddMinutes(2));

        Assert.Equal(Now.AddMinutes(2) + Limit, HostHoldRules.NextDeadline([first, second], Limit, Now));
        Assert.Equal(Now.AddMinutes(2) + Limit, HostHoldRules.NextDeadline([first, second], Limit, Now.AddMinutes(2) + Limit - TimeSpan.FromSeconds(1)));

        // もう来た期限（ちょうども）は数えない（その頼みは、次の見直しでやり直す。過ぎた時刻にタイマーを掛け直し続けない）
        Assert.Equal(Now.AddMinutes(5) + Limit, HostHoldRules.NextDeadline([first, second], Limit, Now.AddMinutes(2) + Limit));
        Assert.Null(HostHoldRules.NextDeadline([first, second], Limit, Now.AddMinutes(5) + Limit));
        Assert.Null(HostHoldRules.NextDeadline([], Limit, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostHoldRules.NextDeadline([first], TimeSpan.Zero, Now));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostHoldRules.Decide([first], HostEquipmentBook.Empty, [], Now, TimeSpan.Zero));
    }

    // ---- 頼みの、配車への頼み方の移り変わり ----

    [Fact]
    public void 待たせている頼みは配車へ頼むと搬送を持ち取りやめると頼まないまま終わる()
    {
        var held = Held("C-1", W1, Loader, Device(Fr1));

        var requested = held.Requested(new TransportId(3), holdsAcceptance: true);
        var canceled = held.Advance(HostTransportProgress.Canceled, HostWaitingReason.NotWaiting, Now);

        Assert.Equal(new HostDispatch.Requested(new TransportId(3)) { HoldsAcceptance = true }, requested.Dispatch);
        Assert.Equal(new HostDispatch.Requested(new TransportId(3)), requested.WithoutAcceptance().Dispatch);
        Assert.Same(held, held.WithoutAcceptance()); // 押さえていなければ、変えない
        Assert.True(canceled.Ended);
        Assert.IsType<HostDispatch.NeverRequested>(canceled.Dispatch);
        Assert.Throws<InvalidOperationException>(() => requested.Requested(new TransportId(4), holdsAcceptance: false)); // 2度は頼まない
    }
}
