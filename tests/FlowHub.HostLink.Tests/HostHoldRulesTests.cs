using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// ワークのコネクテッド：装置とローダーの知らせの覚え（<see cref="HostEquipmentBook"/>）と、頼みを待たせるか運ぶかの判断（<see cref="HostHoldRules"/>）。
/// 副作用のない計算なので、表で確かめる（docs/domain.md「ワークのモード」の「コネクテッドの中身」）。
/// </summary>
public class HostHoldRulesTests
{
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Fr1 = new("FR0001");
    private static readonly DeviceSerialNumber Dc1 = new("DC0001");
    private static readonly WorkId W1 = new("W-1");
    private static readonly WorkId W2 = new("W-2");
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);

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

    private static HostHeardEquipment Heard(WorkAcceptor place, bool accepting, params WorkId[] works) =>
        new(place, accepting ? HostAcceptance.OpenSince(Now) : HostAcceptance.NotOpen, works);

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
    public void 知らせを送る相手だということだけを覚えられる()
    {
        var heard = HostEquipmentBook.Empty.Hear(Device(Fr1));
        var again = heard.Book.Hear(Device(Fr1));

        Assert.Equal((HostAcceptance.NotOpen, 0), (Assert.Single(heard.Writes).Acceptance, Assert.Single(heard.Writes).Works.Count));
        Assert.Empty(again.Writes);
    }

    // ---- 待たせるか、運ぶか ----

    [Fact]
    public void 知らせを一度も受けていない装置へは待たせずに運ぶ()
    {
        var decisions = HostHoldRules.Decide([Held("C-1", W1, Loader, Device(Fr1)), Held("C-2", W2, Device(Dc1), Loader)], HostEquipmentBook.Empty, []);

        Assert.Equal([("C-1", "release"), ("C-2", "release")], Summary(decisions));
    }

    [Fact]
    public void 搬送先の装置が受け入れできると知らせていなければ待たせ知らせがあれば知らせを押さえて運ぶ()
    {
        var command = Held("C-1", W1, Loader, Device(Fr1));

        Assert.Equal([("C-1", "DestinationNotAccepting")], Summary(HostHoldRules.Decide([command], Book(Heard(Device(Fr1), accepting: false)), [])));
        Assert.Equal([("C-1", "release+acceptance")], Summary(HostHoldRules.Decide([command], Book(Heard(Device(Fr1), accepting: true)), [])));

        // 知らせは、もう運ぶ途中の搬送が押さえている：次の知らせを待つ
        Assert.Equal([("C-1", "DestinationNotAccepting")], Summary(HostHoldRules.Decide([command], Book(Heard(Device(Fr1), accepting: true)), [Device(Fr1)])));
    }

    [Fact]
    public void 搬送元の装置から加工が終わったが来ていなければ待たせ来ていれば運ぶ()
    {
        var command = Held("C-1", W1, Device(Fr1), Loader);

        Assert.Equal([("C-1", "SourceNotFinished")], Summary(HostHoldRules.Decide([command], Book(Heard(Device(Fr1), accepting: true)), [])));
        Assert.Equal([("C-1", "SourceNotFinished")], Summary(HostHoldRules.Decide([command], Book(Heard(Device(Fr1), accepting: false, W2)), []))); // ほかのワークの知らせ
        Assert.Equal([("C-1", "release")], Summary(HostHoldRules.Decide([command], Book(Heard(Device(Fr1), accepting: false, W1)), [])));
    }

    [Fact]
    public void ローダーが搬送元や搬送先のときはローダーの知らせがあっても待たせない()
    {
        var book = Book(Heard(Loader, accepting: false));

        var decisions = HostHoldRules.Decide([Held("C-1", W1, Loader, Device(Fr1)), Held("C-2", W2, Device(Dc1), Loader)], book, []);

        Assert.Equal([("C-1", "release"), ("C-2", "release")], Summary(decisions));
    }

    [Fact]
    public void 搬送元も搬送先も待つなら搬送元のわけを先にし搬送先の知らせは押さえない()
    {
        var both = Held("C-1", W1, Device(Fr1), Device(Dc1));
        var other = Held("C-2", W2, Loader, Device(Dc1), acceptedAt: Now.AddMinutes(1));
        var book = Book(Heard(Device(Fr1), accepting: false), Heard(Device(Dc1), accepting: true));

        var decisions = HostHoldRules.Decide([both, other], book, []);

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

        var all = HostHoldRules.Decide([late, early, ranked, sameAsEarly], book, []);
        var unranked = HostHoldRules.Decide([late, sameAsEarly, early], book, []);

        Assert.Equal(
            [("C-3", "release+acceptance"), ("C-2", "DestinationNotAccepting"), ("C-4", "DestinationNotAccepting"), ("C-1", "DestinationNotAccepting")],
            Summary(all));
        Assert.Equal([("C-2", "release+acceptance"), ("C-4", "DestinationNotAccepting"), ("C-1", "DestinationNotAccepting")], Summary(unranked));
    }

    [Fact]
    public void 判断にはわけを添える()
    {
        var book = Book(Heard(Device(Fr1), accepting: false), Heard(Device(Dc1), accepting: true));

        var decisions = HostHoldRules.Decide([Held("C-1", W1, Loader, Device(Fr1)), Held("C-2", W2, Loader, Device(Dc1))], book, []);

        Assert.All(decisions, d => Assert.False(string.IsNullOrWhiteSpace(d.Why)));
        Assert.Contains("FR0001", decisions[0].Why, StringComparison.Ordinal);
        Assert.Contains("DC0001", decisions[1].Why, StringComparison.Ordinal);
    }

    [Fact]
    public void 待たせていない頼みは判断しない()
    {
        var requested = Held("C-1", W1, Loader, Device(Fr1)).Requested(new TransportId(1), holdsAcceptance: false);

        Assert.Throws<ArgumentException>(() => HostHoldRules.Decide([requested], HostEquipmentBook.Empty, []));
    }

    // ---- 頼みの、配車への頼み方の移り変わり ----

    [Fact]
    public void 待たせている頼みは配車へ頼むと搬送を持ち取りやめると頼まないまま終わる()
    {
        var held = Held("C-1", W1, Loader, Device(Fr1));

        var requested = held.Requested(new TransportId(3), holdsAcceptance: true);
        var canceled = held.Advance(HostTransportProgress.Canceled, HostWaitingReason.NotWaiting);

        Assert.Equal(new HostDispatch.Requested(new TransportId(3)) { HoldsAcceptance = true }, requested.Dispatch);
        Assert.Equal(new HostDispatch.Requested(new TransportId(3)), requested.WithoutAcceptance().Dispatch);
        Assert.Same(held, held.WithoutAcceptance()); // 押さえていなければ、変えない
        Assert.True(canceled.Ended);
        Assert.IsType<HostDispatch.NeverRequested>(canceled.Dispatch);
        Assert.Throws<InvalidOperationException>(() => requested.Requested(new TransportId(4), holdsAcceptance: false)); // 2度は頼まない
    }
}
