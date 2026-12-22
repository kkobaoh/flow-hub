using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Infrastructure;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

/// <summary>入れ物の記録の DB（消耗品のスタンダード）のテスト。メモリ上の SQLite を使う。</summary>
public sealed class ContainerStoreTests : IDisposable
{
    private static readonly PlateTypeId Blade = new("BLADE");
    private static readonly DateTimeOffset At = new(2026, 12, 16, 9, 0, 0, TimeSpan.Zero);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public ContainerStoreTests() => _connection.Open();

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>同じ接続を使うので、開き直すと「次に起動したとき」と同じになる。</summary>
    private async Task<ContainerLedger> OpenAsync()
    {
        using var consumables = ConsumablesFixture.Create();
        return await ConsumablesDatabase.OpenContainerLedgerAsync(
            builder => builder.UseSqlite(_connection),
            (context, cancellationToken) => context.Database.EnsureCreatedAsync(cancellationToken),
            consumables,
            new NoDispatching(),
            new RecordingTransferDesk(),
            new IgnoringPublisher(),
            new FakeTimeProvider(At),
            "hostlink-consumables",
            TimeSpan.FromSeconds(10),
            Token);
    }

    [Fact]
    public async Task 記録を残して開き直すと戻りAGVの中だったものは所在不明にして残し直す()
    {
        var store = new DbContainerStore(() => new ConsumablesDbContext(new DbContextOptionsBuilder<ConsumablesDbContext>().UseSqlite(_connection).Options));
        using (var first = await OpenAsync())
        {
            Assert.Empty(first.Containers());
        }

        ContainerRecord[] records =
        [
            new(new ContainerId("P-1"), Blade, new ContainerAt(ContainerPlace.Station(new StationSerialNumber("ST0001"))), At),
            new(new ContainerId("P-2"), Blade, new ContainerAt(ContainerPlace.Device(new DeviceSerialNumber("AA0001"))), At.AddMinutes(1)),
            new(new ContainerId("P-3"), Blade, new ContainerInAgv(new TransportId(7)), At),
            new(new ContainerId("P-4"), new PlateTypeId("BOARD"), new ContainerLost(ContainerLostReason.IdMismatch), At),
            new(new ContainerId("P-5"), Blade, new ContainerLost(ContainerLostReason.TransferInterrupted), At),
        ];
        foreach (var record in records)
        {
            await store.SaveAsync(record, Token);
        }

        await store.SaveAsync(records[0] with { Location = new ContainerLost(ContainerLostReason.Restarted) }, Token); // 書き換える
        await store.SaveAsync(records[0], Token);
        await store.DeleteAsync(new ContainerId("P-5"), Token);
        Assert.Equal(records[..5].Take(4), await store.LoadAsync(Token));

        using var reopened = await OpenAsync();
        var lost = records[2] with { Location = new ContainerLost(ContainerLostReason.Restarted) };
        Assert.Equal([records[0], records[1], lost, records[3]], reopened.Containers());
        Assert.Equal([lost], reopened.LostOnRestart);
        Assert.Equal(lost, (await store.LoadAsync(Token))[2]);
    }
}
