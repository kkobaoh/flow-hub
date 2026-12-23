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
    private Task<IEquipmentRegistry> OpenAsync() =>
        EquipmentDatabase.OpenAsync(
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

        Assert.Equal([new DeviceRegistration(new DeviceSerialNumber("1号機"), new PanelId("D2"), new DeviceKind("研削"))], reopened.ListDevices());
    }

    [Fact]
    public async Task 加えたステーションと変えた受け渡しパネルは開き直しても残り消したステーションは残らない()
    {
        var registry = await OpenAsync();
        await registry.AddAsync(new StationRegistration(new StationSerialNumber("ST0001"), new PanelId("D1")), Panels, Token);
        await registry.AddAsync(new StationRegistration(new StationSerialNumber("ST0002"), new PanelId("D2")), Panels, Token);
        await registry.RemoveAsync(new StationSerialNumber("ST0002"), Token);
        await registry.UpdateAsync(new StationRegistration(new StationSerialNumber("ST0001"), new PanelId("D2")), Panels, Token);

        var reopened = await OpenAsync();

        Assert.Equal([new StationRegistration(new StationSerialNumber("ST0001"), new PanelId("D2"))], reopened.ListStations());
    }

    [Fact]
    public async Task 加えたローダーと変えた受け渡しパネルは開き直しても残り消したローダーは残らない()
    {
        var registry = await OpenAsync();
        await registry.AddAsync(new LoaderRegistration(new LoaderSerialNumber("LD0001"), new PanelId("D1"), new LoaderKind("LD")), Panels, Token);
        await registry.AddAsync(new LoaderRegistration(new LoaderSerialNumber("LD0002"), new PanelId("D2"), new LoaderKind("LD")), Panels, Token);
        await registry.RemoveAsync(new LoaderSerialNumber("LD0002"), Token);
        await registry.UpdateAsync(new LoaderRegistration(new LoaderSerialNumber("LD0001"), new PanelId("D2"), new LoaderKind("搬入口")), Panels, Token);

        var reopened = await OpenAsync();

        Assert.Equal([new LoaderRegistration(new LoaderSerialNumber("LD0001"), new PanelId("D2"), new LoaderKind("搬入口"))], reopened.ListLoaders());
    }
}
