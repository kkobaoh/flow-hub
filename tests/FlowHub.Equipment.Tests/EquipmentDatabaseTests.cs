using FlowHub.Equipment.Contracts;
using FlowHub.Equipment.Infrastructure;
using FlowHub.Map.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.Equipment.Tests;

/// <summary>装置の登録を DB に残すテスト。メモリ上の SQLite を使う（同じ接続を開いている間だけ中身が残る）。</summary>
public sealed class EquipmentDatabaseTests : IDisposable
{
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("D1"), new("D2") };

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public EquipmentDatabaseTests() => _connection.Open();

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>登録を開く。同じ接続を使うので、開き直すと「次に起動したとき」と同じになる。</summary>
    private Task<IDeviceRegistry> OpenAsync() =>
        EquipmentDatabase.OpenDevicesAsync(
            builder => builder.UseSqlite(_connection),
            (context, cancellationToken) => context.Database.EnsureCreatedAsync(cancellationToken),
            Token);

    [Fact]
    public async Task 加えた装置と変えた中身は開き直しても残り消した装置は残らない()
    {
        var registry = await OpenAsync();
        await registry.AddAsync(new DeviceRegistration(new DeviceSerialNumber("DR0001"), new PanelId("D1"), new DeviceKind("DR")), Panels, Token);
        await registry.AddAsync(new DeviceRegistration(new DeviceSerialNumber("1号機"), new PanelId("D2"), new DeviceKind("ダイサー")), Panels, Token);
        await registry.UpdateAsync(new DeviceRegistration(new DeviceSerialNumber("1号機"), new PanelId("D2"), new DeviceKind("研削")), Panels, Token);
        await registry.RemoveAsync(new DeviceSerialNumber("DR0001"), Token);

        var reopened = await OpenAsync();

        Assert.Equal([new DeviceRegistration(new DeviceSerialNumber("1号機"), new PanelId("D2"), new DeviceKind("研削"))], reopened.List());
    }
}
