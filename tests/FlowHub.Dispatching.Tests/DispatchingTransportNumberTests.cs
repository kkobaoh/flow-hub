using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 搬送の番号を DB に残し、再起動のあとも続きから数えるテスト（docs/domain/dispatching.md「搬送の番号」）。メモリ上の SQLite を使う。
/// </summary>
public sealed class DispatchingTransportNumberTests : IDisposable
{
    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public DispatchingTransportNumberTests() => _connection.Open();

    public void Dispose() => _connection.Dispose();

    /// <summary>同じ接続を使うので、開き直すと「次に起動したとき」と同じになる。</summary>
    private Task<IDispatchingStore> OpenAsync() =>
        DispatchingDatabase.OpenAsync(
            builder => builder.UseSqlite(_connection),
            (context, cancellationToken) => context.Database.EnsureCreatedAsync(cancellationToken),
            TestContext.Current.CancellationToken);

    private static DispatchingService Start(IDispatchingStore store)
    {
        var traffic = new FakeTraffic();
        traffic.SetAgv(A);
        return new DispatchingService(traffic, MapStore(), new RecordingPublisher(), new FakeTimeProvider(Now), store);
    }

    [Fact]
    public async Task 再起動のあとも前の番号より大きい番号を付ける()
    {
        using var first = Start(await OpenAsync());
        var one = await first.RequestTransportAsync(Order(), None);
        var two = await first.RequestTransportAsync(Order(), None);

        using var restarted = Start(await OpenAsync());
        var three = await restarted.RequestTransportAsync(Order(), None);

        Assert.True(one.Value < two.Value);
        Assert.True(three.Value > two.Value, $"再起動のあとの番号 {three.Value} が、前の番号 {two.Value} より大きくありません。");
    }

    [Fact]
    public async Task まだ番号を付けたことがなければ1から付ける()
    {
        using var service = Start(await OpenAsync());

        Assert.Equal(1, (await service.RequestTransportAsync(Order(), None)).Value);
    }
}
