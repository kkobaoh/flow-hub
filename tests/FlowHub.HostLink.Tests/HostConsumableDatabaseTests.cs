using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.HostLink.Infrastructure;
using FlowHub.Works.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace FlowHub.HostLink.Tests;

/// <summary>受けた入れ物の頼みと、入れ物の報告を DB に残すテスト（消耗品のスタンダード）。メモリ上の SQLite を使う。</summary>
public sealed class HostConsumableDatabaseTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 18, 0, 0, TimeSpan.FromHours(9));
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly HostCommandId C2 = new("C-2");
    private static readonly ContainerId P1 = new("P-1");
    private static readonly ContainerPlace St1 = ContainerPlace.Station(new StationSerialNumber("ST0001"));
    private static readonly ContainerPlace Aa1 = ContainerPlace.Device(new DeviceSerialNumber("AA0001"));

    private readonly SqliteConnection _connection = new("Data Source=:memory:");
    private readonly DbContextOptions<HostLinkDbContext> _options;

    public HostConsumableDatabaseTests()
    {
        _connection.Open();
        _options = new DbContextOptionsBuilder<HostLinkDbContext>().UseSqlite(_connection).Options;
        using var context = new HostLinkDbContext(_options);
        context.Database.EnsureCreated();
    }

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private DbHostContainerCommandRepository Commands() => new(() => new HostLinkDbContext(_options));

    private DbHostReportRepository Reports() => new(() => new HostLinkDbContext(_options));

    [Fact]
    public async Task 受けた入れ物の頼みは中身と答えと進み具合ごと残り書き換えられる()
    {
        var full = new HostContainerCommand(
            new HostContainerTransportRequest(C1, P1, new PlateTypeId("BLADE"), Aa1) { Source = HostContainerSource.At(St1), Priority = WorkPriority.Rank(3), NeededBy = HostNeededBy.At(Now) },
            St1,
            new TransportId(5),
            new HostRequestAccepted(HostWaitingReason.OperationStopped),
            Now)
        {
            Progress = HostTransportProgress.Waiting,
            Waiting = HostWaitingReason.OperationStopped,
        };
        var plain = new HostContainerCommand(new HostContainerTransportRequest(C2, new ContainerId("P-2"), new PlateTypeId("BOARD"), St1), Aa1, new TransportId(6), new HostRequestAccepted(HostWaitingReason.NotWaiting), Now.AddMinutes(1));
        await Commands().SaveAsync(full, Token);
        await Commands().SaveAsync(plain, Token);

        Assert.Equal([full, plain], (await Commands().LoadAsync(Token)).OrderBy(c => c.Request.Command.Value, StringComparer.Ordinal));

        var completed = full.Advance(HostTransportProgress.Completed, HostWaitingReason.NotWaiting, Now.AddMinutes(5));
        await Commands().SaveAsync(completed, Token);
        Assert.Equal(completed, (await Commands().LoadAsync(Token)).Single(c => c.Request.Command == C1));
    }

    [Fact]
    public async Task 受けた入れ物の頼みの覚えをコマンドIDで消せる()
    {
        await Commands().SaveAsync(new HostContainerCommand(new HostContainerTransportRequest(C1, P1, new PlateTypeId("BLADE"), Aa1), St1, new TransportId(5), new HostRequestAccepted(HostWaitingReason.NotWaiting), Now), Token);
        await Commands().SaveAsync(new HostContainerCommand(new HostContainerTransportRequest(C2, new ContainerId("P-2"), new PlateTypeId("BOARD"), St1), Aa1, new TransportId(6), new HostRequestAccepted(HostWaitingReason.NotWaiting), Now), Token);

        await Commands().DeleteAsync([C1], Token);

        Assert.Equal([C2], (await Commands().LoadAsync(Token)).Select(c => c.Request.Command));
    }

    [Fact]
    public async Task 入れ物の報告も帳面に残って読み直せる()
    {
        HostReportContent[] contents =
        [
            new HostContainerProgressReport(C1, P1, HostTransportProgress.Loaded),
            new HostContainerProgressReport(C1, P1, HostTransportProgress.Waiting, HostWaitingReason.NoRoute),
            new HostContainerLocationReport(P1, HostWorkPlace.Outside, HostWorkPlace.Of(St1)),
            new HostContainerLocationReport(P1, HostWorkPlace.Agv, HostWorkPlace.Of(Aa1)),
            new HostContainerIdMismatchReport(C1, P1, new ContainerId("P-9")),
        ];
        var reports = contents.Select((content, index) => new HostReport(index + 1, Now.AddSeconds(index), content)).ToArray();

        await Reports().SaveAsync(reports.Length, reports, [], Token);

        Assert.Equal(reports, (await Reports().LoadAsync(Token)).Pending);
    }
}
