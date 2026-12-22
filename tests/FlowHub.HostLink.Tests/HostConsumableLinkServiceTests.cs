using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;
using static FlowHub.HostLink.Tests.HostConsumableSite;

namespace FlowHub.HostLink.Tests;

/// <summary>上位との連携の窓口（消耗品のスタンダード）：入れ物の搬送の頼みの受け付け、取りやめ、外へ出た知らせ、報告、問い合わせ、再起動。</summary>
public sealed class HostConsumableLinkServiceTests
{
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly HostCommandId C2 = new("C-2");
    private static readonly ContainerId P1 = new("P-1");
    private static readonly ContainerId P2 = new("P-2");
    private static readonly HostRequestAccepted AcceptedNow = new(HostWaitingReason.NotWaiting);
    private static readonly HostWorkPlace StationPlace = HostWorkPlace.Of(St1Place);
    private static readonly HostWorkPlace DevicePlace = HostWorkPlace.Of(Aa1Place);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>ステーション ST0001 から装置 AA0001 へ（知らない ID なので、搬送元を添える）。</summary>
    private static HostContainerTransportRequest IntoDevice(HostCommandId command, ContainerId container) =>
        new(command, container, Blade, Aa1Place) { Source = HostContainerSource.At(St1Place) };

    private static HostContainerProgressReport Progress(HostCommandId command, ContainerId container, HostTransportProgress progress) => new(command, container, progress);

    [Fact]
    public async Task 知らない入れ物を搬送元を添えて頼むとそこにある記録を作って配車へ頼み所在の変化と受けたを報告する()
    {
        using var site = await HostConsumableSite.CreateAsync(Token);

        var answer = await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token);
        await site.SettleAsync(Token);

        Assert.Equal(AcceptedNow, answer);
        Assert.Equal(new ContainerAt(St1Place), Assert.Single(site.Containers.Containers()).Location);
        var (transport, order) = Assert.Single(site.Dispatching.Orders);
        Assert.Equal([P1.CargoRef], order.CargoRefs);
        Assert.Equal(
            new TransportOrder(
                HostLinkTransports.ConsumableRequester, order.CargoRefs, new PanelId("S1"), "station:ST0001", new PanelId("D"), "device:AA0001", new CarrierTypeId("X"), TransportPriority.Unranked, Start),
            order);
        Assert.Equal([new HostContainerLocationReport(P1, HostWorkPlace.Outside, StationPlace), Progress(C1, P1, HostTransportProgress.Accepted)], site.Received);
        Assert.Equal(
            [new HostContainerTransportStatus(C1, P1, Blade, StationPlace, DevicePlace, HostTransportProgress.Accepted, HostWaitingReason.NotWaiting)],
            site.Link.Transports());
        Assert.Equal(new Dictionary<TransportId, ContainerId> { [transport] = P1 }, site.Link.ActiveTrips());
    }

    [Fact]
    public async Task 断った頼みは覚えず原因を直してから同じコマンドIDで頼み直せ同じ中身の頼みには前の答えを返す()
    {
        using var site = await HostConsumableSite.CreateAsync(Token, carrier: false);

        Assert.Equal(new HostRequestRefused(HostRequestRefusal.CarrierNotDecided), await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token));
        Assert.Empty(site.Containers.Containers()); // 断ったので、記録も作らない
        await site.Consumables.SetPlateCarrierAsync(new CarrierTypeId("X"), Token);

        Assert.Equal(AcceptedNow, await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token));
        Assert.Equal(AcceptedNow, await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token));
        Assert.Equal(new HostRequestRefused(HostRequestRefusal.CommandIdReused), await site.Link.RequestTransportAsync(IntoDevice(C1, P2), Token));
        Assert.Equal(new HostRequestRefused(HostRequestRefusal.AlreadyInTransport), await site.Link.RequestTransportAsync(IntoDevice(C2, P1), Token));
        Assert.Single(site.Dispatching.Orders);
    }

    [Fact]
    public async Task 運転状態が停止のあいだの頼みは受けて待っていると答え報告する()
    {
        using var site = await HostConsumableSite.CreateAsync(Token);
        site.Dispatching.IsRunning = false;

        var answer = await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token);
        await site.SettleAsync(Token);

        Assert.Equal(new HostRequestAccepted(HostWaitingReason.OperationStopped), answer);
        Assert.Equal(
            [Progress(C1, P1, HostTransportProgress.Accepted), new HostContainerProgressReport(C1, P1, HostTransportProgress.Waiting, HostWaitingReason.OperationStopped)],
            site.Received.OfType<HostContainerProgressReport>());
    }

    [Fact]
    public async Task 割り当て積んで降ろして終わるまでの進み具合と所在の変化を起きた順に報告する()
    {
        using var site = await HostConsumableSite.CreateAsync(Token);
        await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token);
        var transport = site.Dispatching.Orders[0].Id;

        await site.PublishAsync(new TransportAssigned(site.Metadata(transport), transport, HostLinkTransports.ConsumableRequester, new AgvSerialNumber("AG0001"), site.Time.GetUtcNow()), Token);
        await site.TransferAsync(transport, TransferSide.Load, St1Place, P1, P1, Token);
        await site.TransferAsync(transport, TransferSide.Unload, Aa1Place, P1, P1, Token);
        await site.PublishAsync(new TransportCompleted(site.Metadata(transport), transport, HostLinkTransports.ConsumableRequester), Token);

        Assert.Equal(
            [
                new HostContainerLocationReport(P1, HostWorkPlace.Outside, StationPlace),
                Progress(C1, P1, HostTransportProgress.Accepted),
                Progress(C1, P1, HostTransportProgress.AgvAssigned),
                Progress(C1, P1, HostTransportProgress.Loaded),
                new HostContainerLocationReport(P1, StationPlace, HostWorkPlace.Agv),
                Progress(C1, P1, HostTransportProgress.Unloaded),
                new HostContainerLocationReport(P1, HostWorkPlace.Agv, DevicePlace),
                Progress(C1, P1, HostTransportProgress.Completed),
            ],
            site.Received);
        Assert.Equal([transport, transport], site.Dispatching.TransfersCompleted);
        Assert.Empty(site.Link.Transports());
        Assert.Equal([new HostContainerLocation(P1, Blade, DevicePlace)], site.Link.ContainerLocations());
    }

    [Fact]
    public async Task 相手が約束と違う入れ物のIDを知らせたら照合の結果と所在不明を報告する()
    {
        using var site = await HostConsumableSite.CreateAsync(Token);
        await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token);
        var transport = site.Dispatching.Orders[0].Id;

        await site.TransferAsync(transport, TransferSide.Load, St1Place, P1, P2, Token);

        Assert.Equal(
            [new HostContainerLocationReport(P1, StationPlace, HostWorkPlace.Unknown), new HostContainerIdMismatchReport(C1, P1, P2)],
            site.Received.Skip(2));
        Assert.Equal(new ContainerLost(ContainerLostReason.IdMismatch), Assert.Single(site.Containers.Containers()).Location);
    }

    [Fact]
    public async Task 取りやめの頼みは配車の取りやめの結果をそのまま返し取りやめたら報告する()
    {
        using var site = await HostConsumableSite.CreateAsync(Token);
        await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token);

        Assert.Equal(HostCancelResult.UnknownCommand, await site.Link.CancelAsync(C2, Token));
        Assert.Equal(HostCancelResult.Canceled, await site.Link.CancelAsync(C1, Token));
        Assert.Equal(HostCancelResult.NotCancelable, await site.Link.CancelAsync(C1, Token));
        await site.SettleAsync(Token);

        Assert.Equal(Progress(C1, P1, HostTransportProgress.Canceled), site.Received[^1]);
        Assert.Empty(site.Link.Transports());
    }

    [Fact]
    public async Task 外へ出た入れ物は記録から外して所在の変化を報告し積む前の搬送を取りやめる()
    {
        using var site = await HostConsumableSite.CreateAsync(Token);
        await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token);

        Assert.Equal(HostTakenOutResult.UnknownWork, await site.Link.ReportTakenOutAsync(P2, Token));
        Assert.Equal(HostTakenOutResult.Removed, await site.Link.ReportTakenOutAsync(P1, Token));
        await site.SettleAsync(Token);

        Assert.Empty(site.Containers.Containers());
        Assert.Equal([site.Dispatching.Orders[0].Id], site.Dispatching.Canceled);
        Assert.Equal(
            [new HostContainerLocationReport(P1, StationPlace, HostWorkPlace.Outside), Progress(C1, P1, HostTransportProgress.Canceled)],
            site.Received.Skip(2));
    }

    [Fact]
    public async Task 再起動したら終わっていなかった頼みを中断したと報告して終わりにし同じコマンドIDには前の答えを返す()
    {
        using var first = await HostConsumableSite.CreateAsync(Token);
        await first.Link.RequestTransportAsync(IntoDevice(C1, P1), Token);
        await first.SettleAsync(Token);
        first.Dispose();

        using var site = await HostConsumableSite.RestartAsync(first, Token);
        await site.SettleAsync(Token);

        Assert.Equal(Progress(C1, P1, HostTransportProgress.Interrupted), site.Received[^1]);
        Assert.Empty(site.Link.Transports());
        Assert.Equal(AcceptedNow, await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token));
        Assert.Empty(site.Dispatching.Orders); // 2度運ばない
    }

    [Fact]
    public async Task 終わった入れ物の頼みの覚えは終わってから30日で消し同じコマンドIDは新しい頼みとして受ける()
    {
        using var first = await HostConsumableSite.CreateAsync(Token);
        await first.Link.RequestTransportAsync(IntoDevice(C1, P1), Token);
        await first.SettleAsync(Token);
        first.Dispose();
        using var site = await HostConsumableSite.RestartAsync(first, Token); // C-1 は中断で終わる
        await site.SettleAsync(Token);

        site.Time.Advance(HostProgressRules.EndedRetention - TimeSpan.FromSeconds(1));
        Assert.Equal(AcceptedNow, await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token));
        Assert.Empty(site.Dispatching.Orders); // まだ覚えている

        site.Time.Advance(TimeSpan.FromSeconds(1)); // ちょうど 30日
        Assert.IsType<HostRequestAccepted>(await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token));
        Assert.Single(site.Dispatching.Orders); // 新しい頼みとして運ぶ

        // 起動のときにも消す
        site.Time.Advance(HostProgressRules.EndedRetention);
        site.Dispose();
        var again = await HostConsumableSite.RestartAsync(site, Token); // 運んでいた C-1 は、ここで中断で終わる（まだ消さない）
        Assert.Equal([C1], again.Commands.Saved.Keys);
        again.Time.Advance(HostProgressRules.EndedRetention);
        again.Dispose();
        using var last = await HostConsumableSite.RestartAsync(again, Token);
        Assert.Empty(last.Commands.Saved);
    }

    [Fact]
    public async Task ほかの要求元の搬送の知らせは扱わない()
    {
        using var site = await HostConsumableSite.CreateAsync(Token);
        await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token);
        await site.SettleAsync(Token);
        var transport = site.Dispatching.Orders[0].Id;

        await site.PublishAsync(new TransportCompleted(site.Metadata(transport), transport, HostLinkTransports.WorkRequester), Token);

        Assert.Equal(HostTransportProgress.Accepted, Assert.Single(site.Link.Transports()).Progress);
    }

    [Fact]
    public async Task AGVの警報と運転の状態はワークの窓口がないときだけ報告する()
    {
        using var alone = await HostConsumableSite.CreateAsync(Token);
        using var withWorks = await HostConsumableSite.CreateAsync(Token, systemReporting: HostSystemReporting.LeftToWorkLink);

        foreach (var site in new[] { alone, withWorks })
        {
            await site.PublishAsync(new AgvFaulted(EventMetadata.CreateRoot("t", site.Time), new AgvSerialNumber("AG0001")), Token);
            await site.PublishAsync(new OperationStarted(EventMetadata.CreateRoot("t", site.Time)), Token);
            await site.Link.NoticeStoppedOnScreenAsync(wasRunning: true, Token);
            await site.SettleAsync(Token);
        }

        Assert.Equal(
            [typeof(HostAlarmReport), typeof(HostOperationReport), typeof(HostOperationReport)],
            alone.Received.Select(r => r.GetType()));
        Assert.Empty(withWorks.Received);
    }

    [Fact]
    public async Task スタートの知らせが届く前に画面で停止してもスタートと停止を起きた順に1回ずつ報告する()
    {
        using var site = await HostConsumableSite.CreateAsync(Token);

        // 起動のときの停止。そのあと、画面でスタートした（配車の知らせは、まだ届いていない）すぐあとに、画面で停止した
        await site.Link.NoticeStoppedOnLaunchAsync(Token);
        await site.Link.NoticeStoppedOnScreenAsync(wasRunning: true, Token);
        await site.PublishAsync(new OperationStarted(EventMetadata.CreateRoot("t", site.Time)), Token); // 遅れて届いた、スタートの知らせ
        await site.SettleAsync(Token);

        Assert.Equal(
            [HostOperationState.Stopped, HostOperationState.Started, HostOperationState.Stopped],
            site.Received.OfType<HostOperationReport>().Select(r => r.State));
    }

    [Fact]
    public async Task 受け渡しの許可を出さなかったときと送れなかったときと終わらないときは警報を報告する()
    {
        using var site = await HostConsumableSite.CreateAsync(Token);
        await site.Link.RequestTransportAsync(IntoDevice(C1, P1), Token);
        var transport = site.Dispatching.Orders[0].Id;

        // 入れ物が積む相手のところにない（装置で積む許可を頼まれた）
        await site.PublishAsync(new TransferPermissionRequested(site.Metadata(transport), transport, HostLinkTransports.ConsumableRequester, [P1.CargoRef], Aa1Place.Endpoint, TransferSide.Load), Token);
        await site.PublishAsync(new ContainerTransferGrantFailed(site.Metadata(transport), transport, P1, "ST0001", "つながらない"), Token);
        await site.PublishAsync(new TransferOverdue(site.Metadata(transport), transport, HostLinkTransports.ConsumableRequester, new AgvSerialNumber("AG0001"), St1Place.Endpoint, TransferSide.Load, TimeSpan.FromMinutes(5)), Token);

        Assert.Equal(
            [HostAlarm.TransferNotGranted, HostAlarm.TransferGrantFailed, HostAlarm.TransferOverdue],
            site.Received.OfType<HostAlarmReport>().Select(a => a.Alarm));
        Assert.All(site.Received.OfType<HostAlarmReport>(), a => Assert.Contains("コマンド C-1", a.Detail, StringComparison.Ordinal));
    }
}
