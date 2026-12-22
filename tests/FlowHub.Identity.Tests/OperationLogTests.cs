using FlowHub.Identity.Contracts;
using FlowHub.Identity.Infrastructure;

namespace FlowHub.Identity.Tests;

/// <summary>画面の操作の記録を DB に残す・絞って読む・消すテスト。</summary>
public sealed class OperationLogTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 22, 9, 0, 0, TimeSpan.FromHours(9));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static OperationRecord Record(int hours, string user, string operation, string target) =>
        new(At.AddHours(hours), user, operation, target, "{}", true, "saved");

    private static string[] TargetsOf(OperationPage page) => [.. page.Entries.Select(entry => entry.Record.Target)];

    [Fact]
    public async Task 新しい順に絞って続きまで読めて古いものを消せる()
    {
        using var database = await SqliteIdentity.CreateAsync(Token);
        var log = new DbOperationLog(database.Options);
        OperationRecord[] records =
        [
            Record(0, "sato", "ワークを指定する", "W-1"),
            Record(1, "suzuki", "ワークを指定する", "W-2"),
            Record(2, "sato", "搬送を取りやめる", "7"),
            Record(3, "sato", "ワークの所在を直す", "W-1"),
        ];
        foreach (var record in records)
        {
            await log.AddAsync(record, Token);
        }

        var first = await log.FindAsync(OperationQuery.Latest(3), Token);
        Assert.Equal(["W-1", "7", "W-2"], TargetsOf(first));
        Assert.Equal(records[3], first.Entries[0].Record);
        Assert.True(first.HasMore);
        var rest = await log.FindAsync(OperationQuery.Latest(3) with { Before = first.Entries[^1].Id }, Token);
        Assert.Equal(["W-1"], TargetsOf(rest));
        Assert.False(rest.HasMore);

        Assert.Equal(["W-1", "7", "W-1"], TargetsOf(await log.FindAsync(OperationQuery.Latest(9) with { UserId = "sato" }, Token)));
        Assert.Equal(["W-2", "W-1"], TargetsOf(await log.FindAsync(OperationQuery.Latest(9) with { Text = "指定" }, Token)));
        Assert.Equal(["W-1", "W-1"], TargetsOf(await log.FindAsync(OperationQuery.Latest(9) with { Text = "W-1" }, Token)));
        Assert.Equal(["7", "W-2"], TargetsOf(await log.FindAsync(OperationQuery.Latest(9) with { From = At.AddHours(1), Until = At.AddHours(3) }, Token))); // 終わりはちょうどを含まない

        await log.PurgeAsync(At.AddHours(2), Token);
        Assert.Equal(["W-1", "7"], TargetsOf(await log.FindAsync(OperationQuery.Latest(9), Token))); // ちょうどは残す
    }
}
