using FlowHub.Api.Composition;
using FlowHub.Dispatching.Application;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;
using static FlowHub.LayoutSimulator.Tests.WorkHostLinkSite;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>
/// インテグレーテッドで上位とつなぐ（このシステムを、1台の装置として上位と通信する。docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）を、
/// AGV を実際に走らせて通す確かめ。仮の上位が入庫の指定を出し、ワークの搬送計画が運ぶ先を決め、配車が AGV を割り当て、交通整理が走らせ、
/// 仮のローダーと装置が受け渡しと加工を終えるまでを、仮の時刻で流す（現場と流し方は <see cref="WorkHostLinkSite"/>）。
/// 現場：ローダー LD0001（パネル L）、装置 AA0001（D。そのまま → フレーム）と AB0001（L3。フレーム → フレーム）、レシピ R1（AA0001 → AB0001）。
/// </summary>
public sealed class WorkCellRunTests
{
    private static readonly WorkId W1 = new("W-1");
    private static readonly HostCommandId D1 = new("D-1");
    private static readonly HostWorkPlace AtLoader = HostWorkPlace.Of(WorkAcceptor.Loader(Ld1));
    private static readonly HostWorkPlace AtAa1 = HostWorkPlace.Of(WorkAcceptor.Device(Aa1));
    private static readonly HostWorkPlace AtAb1 = HostWorkPlace.Of(WorkAcceptor.Device(Ab1));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static HostDesignationRequest Designation(HostCommandId command, WorkId work) => new(command, work, R1, Size12, WorkPriority.None);

    private static WorkStage StageOf(WorkHostLinkSite site, WorkId work) => site.Server.WorkLedger.Works().Single(w => w.Id == work).Stage;

    private static IEnumerable<T> ReportsOf<T>(WorkHostLinkSite site)
        where T : HostReportContent => site.Reports.Select(r => r.Content).OfType<T>();

    [Fact]
    public async Task 入庫したワークに上位が指定すると工程を順に加工してローダーへ戻し取り出されるまでを順に報告する()
    {
        await using var site = await WorkHostLinkSite.StartCellAsync();
        await site.PlaceAgvAsync(Agv1, L2, new Heading(180));

        // 入庫したのに指定がない：報告して待つ（AGV は動かない）
        await site.EnterAsync(W1);
        Assert.IsType<AwaitingDesignation>(StageOf(site, W1));
        await site.RunForAsync(TimeSpan.FromMinutes(1));
        Assert.Equal((L2, 0L), (site.PanelOf(Agv1), site.DistanceOf(Agv1)));
        Assert.Empty(site.Server.Dispatching.ListTransports());

        // 上位が指定する：このシステムが、運ぶ先を決めて、工程を順に運ぶ
        Assert.Equal(new HostDesignationAccepted(HostDesignationState.Designated), await site.Host.DesignateAsync(Designation(D1, W1), Token));
        await site.RunUntilAsync(() => ReportsOf<HostWorkTakenOutReport>(site).Any(), TimeSpan.FromMinutes(20), "取り出されるところまで、進みません。");

        // ワークの入りと出、工程の進み具合、セルの中の搬送の様子、所在の変化が、起きた順に、連番どおりに届く
        Assert.Empty(site.Server.WorkLedger.Works());
        Assert.Equal(
            [new HostWorkEnteredReport(W1, Ld1, HostEntryDesignation.AwaitingDesignation)],
            ReportsOf<HostWorkEnteredReport>(site));
        Assert.Equal([new HostWorkDesignatedReport(W1, R1, HostDesignator.Host)], ReportsOf<HostWorkDesignatedReport>(site));
        Assert.Equal(
            [
                new HostProcessStepReport(W1, 1, Aa1, HostStepState.Started),
                new HostProcessStepReport(W1, 1, Aa1, HostStepState.Finished),
                new HostProcessStepReport(W1, 2, Ab1, HostStepState.Started),
                new HostProcessStepReport(W1, 2, Ab1, HostStepState.Finished),
            ],
            ReportsOf<HostProcessStepReport>(site));
        Assert.Equal(
            [
                new HostWorkLocationReport(W1, AtLoader, HostWorkPlace.Agv),
                new HostWorkLocationReport(W1, HostWorkPlace.Agv, AtAa1),
                new HostWorkLocationReport(W1, AtAa1, HostWorkPlace.Agv),
                new HostWorkLocationReport(W1, HostWorkPlace.Agv, AtAb1),
                new HostWorkLocationReport(W1, AtAb1, HostWorkPlace.Agv),
                new HostWorkLocationReport(W1, HostWorkPlace.Agv, AtLoader),
                new HostWorkLocationReport(W1, AtLoader, HostWorkPlace.Outside),
            ],
            ReportsOf<HostWorkLocationReport>(site));
        var trips = ReportsOf<HostCellTransportReport>(site).ToArray();
        Assert.Equal(3, trips.Select(t => t.Transport).Distinct().Count()); // 3回の搬送（ローダー → AA0001 → AB0001 → ローダー）
        Assert.All(trips.GroupBy(t => t.Transport), trip =>
            Assert.Equal([HostTransportProgress.Loaded, HostTransportProgress.Unloaded, HostTransportProgress.Completed], trip.Select(t => t.Progress)));
        Assert.All(trips, trip => Assert.Equal(W1, trip.Work));
        Assert.Equal([new HostWorkReadyToExitReport(W1, Ld1)], ReportsOf<HostWorkReadyToExitReport>(site));

        var kinds = site.Reports.Select(r => r.Content).ToList();
        Assert.True(kinds.FindIndex(c => c is HostWorkEnteredReport) < kinds.FindIndex(c => c is HostWorkDesignatedReport));
        Assert.True(kinds.FindIndex(c => c is HostWorkDesignatedReport) < kinds.FindIndex(c => c is HostCellTransportReport));
        Assert.True(kinds.FindLastIndex(c => c is HostProcessStepReport) < kinds.FindIndex(c => c is HostWorkReadyToExitReport));
        Assert.True(kinds.FindIndex(c => c is HostWorkReadyToExitReport) < kinds.FindIndex(c => c is HostWorkTakenOutReport));
        Assert.Equal(Enumerable.Range(1, site.Reports.Count).Select(i => (long)i), site.Reports.Select(r => r.Sequence));
        Assert.Equal(site.Reports.Select(r => r.At).Order(), site.Reports.Select(r => r.At));
        Assert.True(site.DistanceOf(Agv1) > 0);
    }

    [Fact]
    public async Task 入庫の前に上位が指定しておくと入庫したら当たってAGVが運び始める()
    {
        await using var site = await WorkHostLinkSite.StartCellAsync();
        await site.PlaceAgvAsync(Agv1, L2, new Heading(180));

        // まだ入庫していない ID への指定：覚えるだけ（物は動かない）
        Assert.Equal(new HostDesignationAccepted(HostDesignationState.AwaitingEntry), await site.Host.DesignateAsync(Designation(D1, W1), Token));
        await site.RunForAsync(TimeSpan.FromMinutes(1));
        Assert.Empty(site.Server.WorkLedger.Works());
        Assert.Equal(W1, Assert.Single(site.Cell.Link.PendingDesignations()).Work);
        Assert.Equal(0L, site.DistanceOf(Agv1));

        // 入庫したら、覚えていた指定が当たり、AGV が、最初の工程の装置へ運ぶ
        await site.EnterAsync(W1);
        Assert.IsType<WorkDesignated>(StageOf(site, W1));
        Assert.Empty(site.Cell.Link.PendingDesignations());
        await site.RunUntilAsync(() => site.LocationOf(W1) is OnDevice { Device: var at } && at == Aa1, TimeSpan.FromMinutes(5), "最初の工程の装置へ、届きません。");

        Assert.Equal(
            [new HostWorkEnteredReport(W1, Ld1, HostEntryDesignation.Designated), new HostWorkDesignatedReport(W1, R1, HostDesignator.Host)],
            site.Reports.Select(r => r.Content).Where(c => c is HostWorkEnteredReport or HostWorkDesignatedReport));
        Assert.Equal(new HostProcessStepReport(W1, 1, Aa1, HostStepState.Started), ReportsOf<HostProcessStepReport>(site).First());
        Assert.Equal(D, site.PanelOf(Agv1));
    }

    [Fact]
    public async Task 上位との通信が切れているあいだは画面で指定できて運びつながったらためた報告が順に届く()
    {
        await using var site = await WorkHostLinkSite.StartCellAsync();
        await site.PlaceAgvAsync(Agv1, L2, new Heading(180));
        await site.EnterAsync(W1);
        var source = site.Server.WorkSettings.DesignationSource();

        // つながっているあいだは、画面から指定できない（上位が指定する現場）
        Assert.Equal(HostScreenDesignation.ByHost, site.Server.WorkHostLink.ScreenDesignation(source));
        Assert.Equal(DesignationResult.DesignatedByUpstream, await site.Server.WorkHostLink.DesignateOnScreenAsync(site.Server.WorkLedger, source, W1, R1, Size12, WorkPriority.None, Token));
        var delivered = site.Reports.Count;

        // 上位との通信が切れた（報告が届かない）
        site.Host.Fail = true;
        await site.EnterAsync(new WorkId("W-2"));
        Assert.Equal(HostConnectionState.Disconnected, site.Server.WorkHostLink.Connection);

        // 切れているあいだだけ、画面で指定できる。指定したワークは、最後まで加工して運ぶ（上位がなくても生産できる）
        Assert.Equal(HostScreenDesignation.StandingIn, site.Server.WorkHostLink.ScreenDesignation(source));
        Assert.Equal(DesignationResult.Designated, await site.Server.WorkHostLink.DesignateOnScreenAsync(site.Server.WorkLedger, source, W1, R1, Size12, WorkPriority.None, Token));
        await site.Server.AfterWorkAsync(Token);
        await site.RunUntilAsync(() => site.Server.WorkLedger.Works().All(w => w.Id != W1), TimeSpan.FromMinutes(20), "切れているあいだに、W-1 が取り出されるところまで進みません。");
        Assert.Equal(delivered, site.Reports.Count); // 報告は、届いていない（帳面にたまっている）
        Assert.Equal(HostConnectionState.Disconnected, site.Server.WorkHostLink.Connection); // 勝手にモードを変えない

        // つながったら、ためた報告が、起きた順に届く（画面で指定したことも）
        site.Host.Fail = false;
        await site.RunUntilAsync(() => ReportsOf<HostWorkTakenOutReport>(site).Any(), TimeSpan.FromMinutes(1), "ためた報告が、届きません。");
        Assert.Equal(HostConnectionState.Connected, site.Server.WorkHostLink.Connection);
        Assert.Equal([new HostWorkDesignatedReport(W1, R1, HostDesignator.Screen)], ReportsOf<HostWorkDesignatedReport>(site));
        Assert.Equal(4, ReportsOf<HostProcessStepReport>(site).Count());
        Assert.Equal(Enumerable.Range(1, site.Reports.Count).Select(i => (long)i), site.Reports.Select(r => r.Sequence));
        Assert.Equal(HostScreenDesignation.ByHost, site.Server.WorkHostLink.ScreenDesignation(source)); // つながったら、画面からは、また指定できない
    }

    [Fact]
    public async Task 画面でスタートしてすぐ停止しスタートの知らせが遅れて届いても上位へはスタートと停止を起きた順に1回ずつ報告する()
    {
        await using var site = await WorkHostLinkSite.StartCellAsync();

        await site.StartAndStopOnScreenWhileDeliveryHeldAsync();

        Assert.Equal(
            [HostOperationState.Stopped, HostOperationState.Started, HostOperationState.Stopped, HostOperationState.Started, HostOperationState.Stopped], // はじめの2つは、起動したときの停止とスタート
            ReportsOf<HostOperationReport>(site).Select(r => r.State));
        Assert.Equal(HostOperationHold.StoppedByPerson, site.Cell.Link.Status().Hold);
    }

    [Fact]
    public async Task 人が画面で止めたら上位からはスタートできず上位が止めたものは上位からスタートできる()
    {
        await using var site = await WorkHostLinkSite.StartCellAsync();
        await site.PlaceAgvAsync(Agv1, L2, new Heading(180));
        await site.EnterAsync(W1);

        // 人が、画面で止める（画面の停止の口と同じ：配車を止めて、止めたことを伝える）
        var wasRunning = site.Server.Dispatching.IsRunning;
        await site.Server.Dispatching.StopAsync(Token);
        await site.Server.WorkHostLink.NoticeOperationStoppedAsync(wasRunning, Token);
        await site.SettleAsync();
        Assert.Equal(HostOperationHold.StoppedByPerson, site.Cell.Link.Status().Hold);

        // 上位は、指定はできるが、スタートはできない：AGV は動かない
        Assert.Equal(new HostDesignationAccepted(HostDesignationState.Designated), await site.Host.DesignateAsync(Designation(D1, W1), Token));
        Assert.Equal(HostStartResult.StoppedByPerson, await site.Host.StartOperationAsync(Token));
        await site.RunForAsync(TimeSpan.FromMinutes(2));
        Assert.False(site.Server.Dispatching.IsRunning);
        Assert.Equal((L2, 0L), (site.PanelOf(Agv1), site.DistanceOf(Agv1)));
        Assert.Equal(new OnLoader(Ld1), site.LocationOf(W1));

        // 人が、画面でスタートする：運び始める
        Assert.Equal(OperationStartResult.Accepted, await site.Server.Dispatching.StartAsync(Token));
        await site.RunUntilAsync(() => site.LocationOf(W1) is InAgv, TimeSpan.FromMinutes(3), "スタートしても、積みません。");

        // 上位が止める：上位からスタートできる。運びかけのワークは、続きから運ぶ
        await site.Host.StopOperationAsync(Token);
        await site.SettleAsync();
        Assert.Equal(HostOperationHold.StoppedByHost, site.Cell.Link.Status().Hold);
        Assert.Equal(HostStartResult.Accepted, await site.Host.StartOperationAsync(Token));
        await site.RunUntilAsync(() => site.LocationOf(W1) is OnDevice { Device: var at } && at == Aa1, TimeSpan.FromMinutes(5), "上位がスタートしても、最初の工程の装置へ届きません。");

        Assert.Equal(
            [HostOperationState.Stopped, HostOperationState.Started, HostOperationState.Stopped, HostOperationState.Started, HostOperationState.Stopped, HostOperationState.Started], // はじめは、起動したときの停止
            ReportsOf<HostOperationReport>(site).Select(r => r.State));
    }
}
