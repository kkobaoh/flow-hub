using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;
using static FlowHub.Dispatching.Tests.DispatchingServiceFixture;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 配車の窓口のテスト：タイマーの処理（受け渡しが終わらないかの確かめ）で起きた例外を、組み立てがつないだ口へ知らせる
/// （docs/domain/system.md「イベントを受けた処理が失敗したとき」と同じ扱い。やり直さない）。
/// </summary>
public class DispatchingTimerFailureTests
{
    /// <summary>受け渡しが終わらないという知らせ（<see cref="TransferOverdue"/>）だけを、公開できずに例外にする。</summary>
    private sealed class OverdueFailingPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent =>
            integrationEvent is TransferOverdue ? throw new InvalidOperationException("公開できません（テストの偽物）。") : Task.CompletedTask;
    }

    /// <summary>搬送元で受け渡しを始めたところまで進める（受け渡しが終わらないかを確かめるタイマーが走る）。</summary>
    private static async Task<(DispatchingService Service, FakeTimeProvider Time, TransportId Id)> TransferringAsync()
    {
        var time = new FakeTimeProvider(Now);
        var traffic = new FakeTraffic();
        traffic.SetAgv(A);
        var service = new DispatchingService(traffic, MapStore(), new OverdueFailingPublisher(), time) { TransferOverdueAfter = TimeSpan.FromMinutes(5) };
        service.RegisterAgv(Agv, CarrierX, goChargeBelowPercent: 20, resumeAtPercent: 80);
        await TestSetup.ReportFullBatteryAsync(service, Agv, Now);
        var id = await service.RequestTransportAsync(Order(), None);
        await service.OnAgvArrivedAsync(new AgvArrived(Meta(), Agv, S), None);
        await service.OnCarrierLoweredAsync(new CarrierLowered(Meta(), Agv), None);
        return (service, time, id);
    }

    [Fact]
    public async Task タイマーの処理で例外が起きたらどの処理かを添えてつないだ口へ知らせる()
    {
        var (service, time, id) = await TransferringAsync();
        using var _1 = service;
        var failures = new List<(string Work, Exception Exception)>();
        service.AttachTimerFailures((work, exception) =>
        {
            failures.Add((work, exception));
            return Task.CompletedTask;
        });

        time.Advance(TimeSpan.FromMinutes(5));
        await service.WhenTimersIdleAsync();

        var failure = Assert.Single(failures);
        Assert.Contains($"transport:{id}", failure.Work, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(failure.Exception);
    }

    [Fact]
    public async Task タイマーの処理で例外が起きても自動ではやり直さず搬送はそのまま進められる()
    {
        var (service, time, id) = await TransferringAsync();
        using var _1 = service;
        var failures = 0;
        service.AttachTimerFailures((_, _) =>
        {
            failures++;
            return Task.CompletedTask;
        });

        time.Advance(TimeSpan.FromMinutes(5));
        await service.WhenTimersIdleAsync();
        time.Advance(TimeSpan.FromMinutes(10));
        await service.WhenTimersIdleAsync();
        await service.ReportTransferCompletedAsync(id, None); // ロックは外れている

        Assert.Equal(1, failures);
        Assert.Equal(AssignedTransportStage.RaisingAtSource, Assert.Single(service.ListAssignments()).Stage);
    }
}
