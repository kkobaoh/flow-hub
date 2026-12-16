using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;

namespace FlowHub.Consumables.Tests;

/// <summary>補充の頼みと、入庫の予定の台帳のテスト（docs/domain/consumables.md「ステーション」）。</summary>
public class ReplenishmentBookTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 9, 0, 0, TimeSpan.Zero);
    private static readonly VarietyId DrillA = new("DR-A");
    private static readonly VarietyId DrillB = new("DR-B");
    private static readonly ConsumableId A1 = new("A-1");
    private static readonly ConsumableId A2 = new("A-2");

    [Fact]
    public void 補充は頼んでまだ入庫されていない数を引いたぶんだけ頼む()
    {
        var book = new ReplenishmentBook();

        Assert.Equal(3, book.Request(DrillA, 3));
        Assert.Equal(0, book.Request(DrillA, 3)); // もう頼んである
        Assert.Equal(0, book.Request(DrillA, 2));
        Assert.Equal(2, book.Request(DrillA, 5)); // 足りない数が増えたぶんだけ
        Assert.Equal(5, book.Outstanding(DrillA));
        Assert.Equal(0, book.Outstanding(DrillB));
        Assert.Throws<ArgumentOutOfRangeException>(() => book.Request(DrillA, 0));
    }

    [Fact]
    public void 入庫したらまだ入庫されていない数を1つ減らし頼んでいない品種は何もしない()
    {
        var book = new ReplenishmentBook();
        book.Request(DrillA, 2);
        book.Request(DrillB, 1);

        book.NoteReplenished(DrillA);
        book.NoteReplenished(new VarietyId("DR-C"));
        Assert.Equal(2, book.TotalOutstanding);

        book.NoteReplenished(DrillA);
        book.NoteReplenished(DrillA); // 頼んだ数より多く入庫しても、0 より減らない
        Assert.Equal(0, book.Outstanding(DrillA));
        Assert.Equal(1, book.TotalOutstanding);
    }

    [Fact]
    public void まだ入庫されていない数を0に戻すと次はまた足りない数だけ頼む()
    {
        var book = new ReplenishmentBook();
        book.Request(DrillA, 3);
        book.TakeChangedOutstanding(Now);

        Assert.True(book.ResetOutstanding(DrillA));
        Assert.Equal([new OutstandingReplenishment(DrillA, 0, Now)], book.TakeChangedOutstanding(Now));
        Assert.False(book.ResetOutstanding(DrillA)); // もう待っていない
        Assert.False(book.ResetOutstanding(DrillB));
        Assert.Empty(book.TakeChangedOutstanding(Now));
        Assert.Equal(3, book.Request(DrillA, 3));
    }

    [Fact]
    public void 入庫の予定は1つのIDに1つで入庫したら予定から外れる()
    {
        var book = new ReplenishmentBook();
        book.Expect(A2, DrillA);
        book.Expect(A1, DrillA);

        Assert.Throws<InvalidOperationException>(() => book.Expect(A1, DrillB));
        Assert.Equal([A1, A2], book.ExpectedOf(DrillA));

        Assert.True(book.TakeExpected(A1, out var variety));
        Assert.Equal(DrillA, variety);
        Assert.False(book.TakeExpected(A1, out _));
        Assert.False(book.IsExpected(A1));
        Assert.True(book.CancelExpectation(A2));
        Assert.False(book.CancelExpectation(A2));
    }

    [Fact]
    public void 品種を消すとその品種の予定と補充の頼みの数も消える()
    {
        var book = new ReplenishmentBook();
        book.Expect(A1, DrillA);
        book.Expect(A2, DrillB);
        book.Request(DrillA, 2);
        book.Request(DrillB, 1);

        book.ForgetVariety(DrillA);

        Assert.False(book.IsExpected(A1));
        Assert.True(book.IsExpected(A2));
        Assert.Equal(1, book.TotalOutstanding);
    }

    [Fact]
    public void 品種の対応なしに入庫したものは忘れるまで覚えている()
    {
        var book = new ReplenishmentBook();
        book.NoteArrivedUnregistered(A1);

        Assert.True(book.ForgetArrivedUnregistered(A1));
        Assert.False(book.ForgetArrivedUnregistered(A1));
    }
}
