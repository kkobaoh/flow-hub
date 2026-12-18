using FlowHub.Consumables.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using static FlowHub.LayoutSimulator.Tests.WorkHostLinkSite;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>
/// 消耗品のスタンダード（docs/domain/host-link.md「消耗品のスタンダード」）を、AGV を実際に走らせて通す確かめ。仮の上位が入れ物（プレート）の搬送を頼み、
/// 配車が AGV を割り当て、交通整理がパネルを予約して走らせ、仮のステーションと装置が、入れ物の ID を添えて受け渡しを終えるまでを、仮の時刻で流す
/// （現場と流し方は <see cref="WorkHostLinkSite.StartConsumableAsync"/>。ステーション ST0001 はパネル L、装置 AA0001 はパネル D）。
/// </summary>
public sealed class ConsumableHostLinkRunTests
{
    private static readonly ContainerId P1 = new("P-1");
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly HostWorkPlace AtStation = HostWorkPlace.Of(ContainerPlace.Station(St1));
    private static readonly HostWorkPlace AtDevice = HostWorkPlace.Of(ContainerPlace.Device(Aa1));
    private static readonly HostRequestAccepted AcceptedNow = new(HostWaitingReason.NotWaiting);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>入れ物を、ステーション ST0001 から装置 AA0001 へ（知らない ID なので、搬送元を添える）。</summary>
    private static HostContainerTransportRequest IntoDevice(HostCommandId command) =>
        new(command, P1, Blade, ContainerPlace.Device(Aa1)) { Source = HostContainerSource.At(ContainerPlace.Station(St1)) };

    private static HostContainerProgressReport Progress(HostCommandId command, HostTransportProgress progress) => new(command, P1, progress);

    [Fact]
    public async Task 画面でスタートしてすぐ停止しスタートの知らせが遅れて届いても上位へはスタートと停止を起きた順に1回ずつ報告する()
    {
        await using var site = await WorkHostLinkSite.StartConsumableAsync();

        await site.StartAndStopOnScreenWhileDeliveryHeldAsync();

        Assert.Equal(
            [HostOperationState.Stopped, HostOperationState.Started, HostOperationState.Stopped, HostOperationState.Started, HostOperationState.Stopped], // はじめの2つは、起動したときの停止とスタート
            site.Reports.Select(r => r.Content).OfType<HostOperationReport>().Select(r => r.State));
    }

    [Fact]
    public async Task 上位の頼みでAGVがステーションへ走って入れ物を積み装置へ走って降ろし進み具合と所在の変化を連番どおりに報告する()
    {
        await using var site = await WorkHostLinkSite.StartConsumableAsync();
        await site.PlaceAgvAsync(Agv1, D, new Heading(0)); // 装置の受け渡しパネルにいる（搬送元のステーションまで、通路を走る）

        Assert.Equal(AcceptedNow, await site.RequestContainerAsync(IntoDevice(C1)));
        Assert.Equal(Agv1, Assert.Single(site.Server.Dispatching.ListAssignments()).Agv);
        Assert.Equal(new ContainerAt(ContainerPlace.Station(St1)), site.ContainerLocationOf(P1));

        // ステーションへ走って、積む：入れ物は AGV の中
        await site.RunUntilAsync(() => site.ContainerProgressOf(C1).Any(p => p.Progress == HostTransportProgress.Loaded), TimeSpan.FromMinutes(2), "積み終えません。");
        Assert.Equal(L, site.PanelOf(Agv1));
        Assert.IsType<ContainerInAgv>(site.ContainerLocationOf(P1));

        // 装置へ走って、降ろして、完了：入れ物は装置にある。AGV は空きに戻る
        await site.RunUntilAsync(() => !site.IsContainerActive(C1), TimeSpan.FromMinutes(2), "搬送が終わりません。");
        Assert.Equal(D, site.PanelOf(Agv1));
        Assert.Equal(6400, site.DistanceOf(Agv1)); // D → P3 → P2 → P1 → L → P1 → P2 → P3 → D
        Assert.Equal(new ContainerAt(ContainerPlace.Device(Aa1)), site.ContainerLocationOf(P1));
        Assert.Empty(site.Server.Dispatching.ListTransports());

        Assert.Equal(
            [
                new HostOperationReport(HostOperationState.Stopped), // 起動したときの停止
                new HostOperationReport(HostOperationState.Started),
                new HostContainerLocationReport(P1, HostWorkPlace.Outside, AtStation),
                Progress(C1, HostTransportProgress.Accepted),
                Progress(C1, HostTransportProgress.AgvAssigned),
                Progress(C1, HostTransportProgress.Loaded),
                new HostContainerLocationReport(P1, AtStation, HostWorkPlace.Agv),
                Progress(C1, HostTransportProgress.Unloaded),
                new HostContainerLocationReport(P1, HostWorkPlace.Agv, AtDevice),
                Progress(C1, HostTransportProgress.Completed),
            ],
            site.Reports.Select(r => r.Content));
        Assert.Equal(Enumerable.Range(1, 10).Select(i => (long)i), site.Reports.Select(r => r.Sequence));
    }

    [Fact]
    public async Task ステーションが積んだ入れ物のIDを取り違えて知らせると入れ物を所在不明にして照合の結果を報告し画面で知らせる()
    {
        await using var site = await WorkHostLinkSite.StartConsumableAsync();
        await site.PlaceAgvAsync(Agv1, D, new Heading(0));
        site.Server.ReportContainerAs(P1, new ContainerId("P-9")); // 仮のステーションが、取り違えた入れ物を知らせる

        Assert.Equal(AcceptedNow, await site.RequestContainerAsync(IntoDevice(C1)));
        await site.RunUntilAsync(() => site.Reports.Any(r => r.Content is HostContainerIdMismatchReport), TimeSpan.FromMinutes(2), "照合の結果を報告しません。");

        Assert.Equal(new ContainerLost(ContainerLostReason.IdMismatch), site.ContainerLocationOf(P1));
        Assert.Equal(new HostContainerIdMismatchReport(C1, P1, new ContainerId("P-9")), site.Reports.Select(r => r.Content).OfType<HostContainerIdMismatchReport>().Single());
        Assert.Contains(new HostContainerLocationReport(P1, AtStation, HostWorkPlace.Unknown), site.Reports.Select(r => r.Content));
        Assert.Contains(site.Server.Notices.Recent, n => n.Title == "受け渡した入れ物の ID が約束と違います");

        // 所在不明にした入れ物は、装置へ降ろす許可を出さない（推測で受け渡さない）。搬送は受け渡しを待ったまま止まり、警報を報告する（人が確かめて取りやめる）
        await site.RunUntilAsync(
            () => site.Reports.Any(r => r.Content is HostAlarmReport { Alarm: HostAlarm.TransferNotGranted }), TimeSpan.FromMinutes(2), "許可を出さなかった警報を報告しません。");
        Assert.Equal(D, site.PanelOf(Agv1));
        Assert.True(site.IsContainerActive(C1));
        Assert.Equal(new ContainerLost(ContainerLostReason.IdMismatch), site.ContainerLocationOf(P1));
        Assert.DoesNotContain(site.ContainerProgressOf(C1), p => p.Progress == HostTransportProgress.Unloaded);
    }

    [Fact]
    public async Task AGVがステーションへ向かっている途中に上位が取りやめると取りやめたと報告しAGVは空きに戻り入れ物はステーションのまま()
    {
        await using var site = await WorkHostLinkSite.StartConsumableAsync();
        await site.PlaceAgvAsync(Agv1, D, new Heading(0));
        Assert.Equal(AcceptedNow, await site.RequestContainerAsync(IntoDevice(C1)));

        // ステーションへ向かって、通路の途中（P2）まで来たところで、上位が取りやめる
        await site.RunUntilAsync(() => site.AgvOf(Agv1).Position is KnownAgvPosition { Panel: var at } && at == P2, TimeSpan.FromMinutes(1), "P2 まで来ません。");
        var canceled = await site.Host.CancelContainerTransportAsync(C1, Token);
        await site.SettleAsync();

        Assert.Equal(HostCancelResult.Canceled, canceled);
        Assert.False(site.IsContainerActive(C1));
        Assert.Equal([Progress(C1, HostTransportProgress.Accepted), Progress(C1, HostTransportProgress.AgvAssigned), Progress(C1, HostTransportProgress.Canceled)], site.ContainerProgressOf(C1));
        Assert.Empty(site.Server.Dispatching.ListAssignments());
        Assert.Equal(new ContainerAt(ContainerPlace.Station(St1)), site.ContainerLocationOf(P1)); // 積む前なので、ステーションのまま

        await site.RunUntilAsync(() => site.AgvOf(Agv1).State == AgvState.Idle, TimeSpan.FromMinutes(1), "AGV が止まりません。");
        Assert.Empty(site.Server.Dispatching.ListTransports());
    }
}
