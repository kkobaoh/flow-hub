using FlowHub.Works.Contracts;
using FlowHub.Works.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Works.Tests;

/// <summary>ワークの設定を DB に残すテスト。メモリ上の SQLite を使う（同じ接続を開いている間だけ中身が残る）。</summary>
public sealed class WorksDatabaseTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public WorksDatabaseTests() => _connection.Open();

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>設定を開く。同じ接続を使うので、開き直すと「次に起動したとき」と同じになる。</summary>
    private Task<IWorkSettings> OpenAsync() =>
        WorksDatabase.OpenAsync(
            builder => builder.UseSqlite(_connection),
            (context, cancellationToken) => context.Database.EnsureCreatedAsync(cancellationToken),
            Token);

    [Fact]
    public async Task 加えたサイズとフレームの種類は開き直しても残り消したものは残らない()
    {
        var settings = await OpenAsync();
        await settings.AddSizeAsync(new WorkSizeId("12インチ"), Token);
        await settings.AddSizeAsync(new WorkSizeId("8インチ"), Token);
        await settings.DeleteSizeAsync(new WorkSizeId("8インチ"), Token);
        await settings.AddFrameTypeAsync(new FrameTypeId("FR"), Token);

        var reopened = await OpenAsync();

        Assert.Equal([new WorkSizeId("12インチ")], reopened.Sizes());
        Assert.Equal([new FrameTypeId("FR")], reopened.FrameTypes());
    }
}
