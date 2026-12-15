using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Tests;

/// <summary>頼んだプレートの台帳の、段階の進み方のテスト（docs/domain/consumables.md「ステーション」「プレート」）。</summary>
public class PlateRequestBookTests
{
    private static readonly DeviceSerialNumber Device = new("D1");
    private static readonly StationSerialNumber Station = new("S1");
    private static readonly PlateTypeId Plate = new("PL");
    private static readonly VarietyId DicingBladeA = new("DA");
    private static readonly ConsumableId A1 = new("A-1");
    private static readonly ConsumableId A2 = new("A-2");
    private static readonly DateTimeOffset T0 = new(2026, 12, 4, 9, 0, 0, TimeSpan.Zero);

    private static PlateNeed Need(int place = 1, params ConsumableId[] designated) =>
        new(Device, place, ConsumableKind.DicingBlade, Plate, [new PlaceCount(DicingBladeA, 2)], designated, DevicePriority.Rank(1), T0);

    /// <summary>頼んで、台帳に反映する。</summary>
    private static PlateRequestRecord Open(PlateRequestBook book, int place = 1, params ConsumableId[] designated)
    {
        var change = Assert.IsType<PlateRequestChange.Saved>(book.Open(Need(place, designated), Station, T0));
        book.Commit(change);
        return change.Record;
    }

    private static PlateRequestRecord Commit(PlateRequestBook book, PlateRequestChange change)
    {
        book.Commit(change);
        return change switch
        {
            PlateRequestChange.Saved saved => saved.Record,
            PlateRequestChange.Removed removed => removed.Record,
            _ => throw new InvalidOperationException("変わっていません。"),
        };
    }

    [Fact]
    public void 頼むと番号を順に付け応答待ちで置き場所の優先度と必要時刻を持つ()
    {
        var book = new PlateRequestBook();

        var first = Open(book, place: 1);
        var second = Open(book, place: 2);

        Assert.Equal((1L, 2L), (first.Id.Value, second.Id.Value));
        Assert.Equal((PlateRequestStage.Requested, DevicePriority.Rank(1), T0, T0), (first.Stage, first.Priority, first.NeededBy, first.RequestedAt));
        Assert.Equal([first, second], book.All);
        Assert.Equal(first, book.For(Device, 1));
    }

    [Fact]
    public void 決めただけでは台帳は変わらず反映して初めて変わる()
    {
        var book = new PlateRequestBook();

        var change = book.Open(Need(), Station, T0);

        Assert.Empty(book.All); // 保存が済むまで、台帳は進めない
        book.Commit(change);
        Assert.Single(book.All);
    }

    [Fact]
    public void もう頼んでいる置き場所には頼まない()
    {
        var book = new PlateRequestBook();
        Open(book);

        Assert.Equal(PlateRequestChange.None, book.Open(Need(), Station, T0));
    }

    [Fact]
    public void 作れると応答があれば段階を進め作れないなら頼みを消す()
    {
        var book = new PlateRequestBook();
        var first = Open(book, place: 1);
        var second = Open(book, place: 2);

        var accepted = Commit(book, book.Answer(first.Id, PlateAnswer.CanMake));
        var refused = book.Answer(second.Id, PlateAnswer.CannotMake);
        book.Commit(refused);

        Assert.Equal(PlateRequestStage.Accepted, accepted.Stage);
        Assert.IsType<PlateRequestChange.Removed>(refused);
        Assert.Equal([accepted], book.All);
    }

    [Fact]
    public void 知らない番号やもう応答した頼みへの応答は何も変えない()
    {
        var book = new PlateRequestBook();
        var request = Open(book);
        book.Commit(book.Answer(request.Id, PlateAnswer.CanMake));

        Assert.Equal(PlateRequestChange.None, book.Answer(request.Id, PlateAnswer.CannotMake)); // 同じ頼みへの2回目の応答
        Assert.Equal(PlateRequestChange.None, book.Answer(new PlateRequestId(99), PlateAnswer.CanMake));
    }

    [Fact]
    public void 応答がなくてもできた知らせでできたものとし2回目の知らせは何も変えない()
    {
        var book = new PlateRequestBook();
        var request = Open(book);

        var made = Commit(book, book.Made(request.Id, [A1, A2]));

        Assert.Equal(PlateRequestStage.Made, made.Stage);
        Assert.Equal([A1, A2], made.Made);
        Assert.True(book.IsOnMadePlate(A1));
        Assert.Equal(PlateRequestChange.None, book.Made(request.Id, [A2]));
        Assert.Equal(PlateRequestChange.None, book.Made(new PlateRequestId(99), [A1]));
    }

    [Fact]
    public void 応答がないことを知らせるのは応答待ちの間に1回だけ()
    {
        var book = new PlateRequestBook();
        var request = Open(book);

        var noticed = Commit(book, book.NoteUnanswered(request.Id));

        Assert.True(noticed.UnansweredNoticed);
        Assert.Equal(PlateRequestChange.None, book.NoteUnanswered(request.Id));
        book.Commit(book.Answer(request.Id, PlateAnswer.CanMake));
        Assert.Equal(PlateRequestChange.None, book.NoteUnanswered(request.Id));
    }

    [Fact]
    public void 届けるのは応答があったかできたプレートでまだ搬送を頼んでいないもの()
    {
        var book = new PlateRequestBook();
        var waiting = Open(book, place: 1);
        var accepted = Commit(book, book.Answer(Open(book, place: 2).Id, PlateAnswer.CanMake));
        var made = Commit(book, book.Made(Open(book, place: 3).Id, [A1]));

        Assert.Equal([accepted, made], book.ToDeliver());

        var delivering = Commit(book, book.SetDelivery(accepted.Id, PlateDelivery.By(new TransportId(7))));
        Assert.Equal([made], book.ToDeliver());
        Assert.Equal([delivering], book.WithDelivery());
        Assert.Equal(PlateRequestStage.Requested, waiting.Stage);

        book.Commit(book.SetDelivery(accepted.Id, PlateDelivery.NotRequested)); // 積む前に取りやめたら、また届ける
        Assert.Equal(2, book.ToDeliver().Count);
        Assert.Equal(PlateRequestChange.None, book.SetDelivery(new PlateRequestId(99), PlateDelivery.NotRequested));
    }

    [Fact]
    public void 頼みを終えると消え知らない番号は何も変えない()
    {
        var book = new PlateRequestBook();
        var request = Open(book);

        Assert.Equal(request, Commit(book, book.Close(request.Id)));

        Assert.Empty(book.All);
        Assert.Equal(PlateRequestChange.None, book.Close(request.Id));
    }

    [Fact]
    public void できる前のプレートは在庫と空のプレートを取ってあるものとして数える()
    {
        var book = new PlateRequestBook();
        var first = Open(book, place: 1, A1); // 2個のうち、1個は指名した A-1
        Open(book, place: 2);
        VarietyId? VarietyOf(ConsumableId id) => id == A1 ? DicingBladeA : null;

        Assert.Equal(3, book.PendingCount(Station, DicingBladeA, VarietyOf)); // 指名したものは除く
        Assert.Equal(2, book.PlatesInMaking(Station, Plate));

        book.Commit(book.Made(first.Id, [A1, A2]));

        Assert.Equal(2, book.PendingCount(Station, DicingBladeA, VarietyOf));
        Assert.Equal(1, book.PlatesInMaking(Station, Plate));
        Assert.Equal(0, book.PlatesInMaking(new StationSerialNumber("S2"), Plate));
    }

    [Fact]
    public void 戻した頼みの次の番号から付ける()
    {
        var book = new PlateRequestBook();
        var restored = new PlateRequestRecord(new PlateRequestId(5), Device, 1, Station, Plate, [new PlaceCount(DicingBladeA, 2)], [], T0, PlateRequestStage.Accepted, [], UnansweredNoticed: false);

        book.Restore(restored);

        Assert.Equal(6, Open(book, place: 2).Id.Value);
    }

    [Fact]
    public void できた中身は品種ごとの個数が頼んだとおりのときだけ合う()
    {
        var book = new PlateRequestBook();
        var request = Open(book);
        var other = new VarietyId("DB");

        Assert.True(PlateRequestBook.ContentsMatch(request, [DicingBladeA, DicingBladeA]));
        Assert.False(PlateRequestBook.ContentsMatch(request, [DicingBladeA]));
        Assert.False(PlateRequestBook.ContentsMatch(request, [DicingBladeA, DicingBladeA, other]));
        Assert.False(PlateRequestBook.ContentsMatch(request, [DicingBladeA, DicingBladeA, null])); // 品種のわからないものが載っている
    }

    [Fact]
    public void 搬送で届けるプレートを引け届け先の置き場所を変えられる()
    {
        var book = new PlateRequestBook();
        var request = Commit(book, book.Made(Open(book, place: 1).Id, [A1]));
        var transport = new TransportId(7);
        book.Commit(book.SetDelivery(request.Id, PlateDelivery.By(transport)));

        Assert.Equal(request.Id, book.DeliveredBy(transport)!.Id);
        Assert.Null(book.DeliveredBy(new TransportId(8)));

        var other = new DeviceSerialNumber("D2");
        var redirected = Commit(book, book.Redirect(request.Id, other, 3, DevicePriority.Rank(4), T0.AddMinutes(9)));

        Assert.Equal((other, 3), (redirected.Device, redirected.Place));
        Assert.Equal((DevicePriority.Rank(4), T0.AddMinutes(9)), (redirected.Priority, redirected.NeededBy)); // 優先度と必要時刻も、新しい置き場所のもの
        Assert.False(book.HasFor(Device, 1)); // もとの置き場所は、頼みのないところに戻る
        Assert.Equal(PlateRequestChange.None, book.Redirect(request.Id, other, 3, DevicePriority.Unranked, T0)); // もうその置き場所
        Assert.Equal(PlateRequestChange.None, book.Redirect(new PlateRequestId(99), other, 3, DevicePriority.Unranked, T0));
    }

    [Fact]
    public void ほかのプレートを頼んでいる置き場所へは届け先を変えられない()
    {
        var book = new PlateRequestBook();
        var first = Open(book, place: 1);
        Open(book, place: 2);

        Assert.Throws<InvalidOperationException>(() => book.Redirect(first.Id, Device, 2, DevicePriority.Unranked, T0));
    }
}
