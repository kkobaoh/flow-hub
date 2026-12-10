using FlowHub.Map.Application;
using FlowHub.Map.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Map.Tests;

/// <summary>
/// マップを DB に残すテストの準備。メモリ上の SQLite を使う（同じ接続を開いている間だけ中身が残る。テストごとに新しい DB になる）。
/// </summary>
public abstract class SqliteMapTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    protected SqliteMapTests() => _connection.Open();

    protected static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _connection.Dispose();
        }
    }

    /// <summary>
    /// マップ置き場を開く。同じ接続を使うので、開き直すと「次に起動したとき」と同じになる。
    /// </summary>
    private protected Task<MapService> OpenAsync() =>
        MapDatabase.OpenServiceAsync(
            builder => builder.UseSqlite(_connection),
            (context, cancellationToken) => context.Database.EnsureCreatedAsync(cancellationToken),
            Token);

    /// <summary>同じ DB を、行のまま読み書きする（置き場を通さずに、落ちたあとの形などを作る）。</summary>
    private protected MapDbContext NewContext() =>
        new(new DbContextOptionsBuilder<MapDbContext>().UseSqlite(_connection).Options);
}
