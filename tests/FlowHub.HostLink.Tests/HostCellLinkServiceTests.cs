using FlowHub.Dispatching.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;
using static FlowHub.HostLink.Tests.HostCellSite;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// セルとしての窓口（上位とつなぐインテグレーテッド。docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）のテスト：
/// 入庫の指定（入庫のあと・前）、コマンド ID の重なり、取り消し、優先度の変更、画面からの指定、運転のスタートと停止、報告、問い合わせ、再起動。
/// ワークの管理は本物、配車と運転状態と上位は代わり。
/// </summary>
public sealed class HostCellLinkServiceTests
{
    private static readonly WorkId W1 = new("W-1");
    private static readonly WorkId W2 = new("W-2");
    private static readonly HostCommandId D1 = new("D-1");
    private static readonly HostCommandId D2 = new("D-2");
    private static readonly TransportId T1 = new(1);
    private static readonly TransportId T2 = new(2);
    private static readonly TransportId T3 = new(3);
    private static readonly HostPlace AtLoader = HostPlace.Of(WorkAcceptor.Loader(Ld1));
    private static readonly HostPlace AtFr1 = HostPlace.Of(WorkAcceptor.Device(Fr1));
    private static readonly HostPlace AtDc1 = HostPlace.Of(WorkAcceptor.Device(Dc1));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static HostDesignationRequest Designation(HostCommandId command, WorkId work, RecipeId? recipe = null, int? priority = null) =>
        new(command, work, recipe ?? R1, Size12, priority is { } rank ? WorkPriority.Rank(rank) : WorkPriority.None);

    private static readonly HostDesignationAccepted AppliedNow = new(HostDesignationState.Designated);
    private static readonly HostDesignationAccepted Remembered = new(HostDesignationState.AwaitingEntry);

    // ---- 入庫の指定 ----

    [Fact]
    public async Task 入庫したのに指定がないワークは入庫したと報告して待ち上位の指定をその場で当てて報告する()
    {
        using var site = await HostCellSite.CreateAsync(Token);

        await site.EnterAsync(W1, Token);
        Assert.Equal([new HostWorkEnteredReport(W1, Ld1, HostEntryDesignation.AwaitingDesignation)], site.Delivered);
        Assert.IsType<AwaitingDesignation>(Assert.Single(site.Ledger.Works()).Stage);

        var answer = await site.Link.DesignateAsync(Designation(D1, W1, priority: 2), Token);
        await site.SettleAsync(Token);

        Assert.Equal(AppliedNow, answer);
        var stage = Assert.IsType<WorkDesignated>(Assert.Single(site.Ledger.Works()).Stage);
        Assert.Equal((R1, Size12, WorkPriority.Rank(2)), (stage.Recipe.Id, stage.Size, stage.Priority));
        Assert.Equal(new HostWorkDesignatedReport(W1, R1, HostDesignator.Host), site.Delivered[^1]);
        Assert.Equal(2, site.Delivered.Count);
        var decided = site.Bus.Published.OfType<HostCellDecided>().Single(d => d.Kind == HostCellDecisionKind.Designation);
        Assert.Contains("D-1", decided.Subject, StringComparison.Ordinal); // 判断のわけを、ログに残せるように知らせる
    }

    [Fact]
    public async Task 入庫の前に届いた指定は覚えておき入庫したら当てて指定済みで入庫したと報告する()
    {
        using var site = await HostCellSite.CreateAsync(Token);

        Assert.Equal(Remembered, await site.Link.DesignateAsync(Designation(D1, W1), Token));
        await site.SettleAsync(Token);

        Assert.Empty(site.Ledger.Works());
        Assert.Empty(site.Delivered); // 覚えただけでは、報告しない（答えで返した）
        Assert.Equal([new HostCellPendingDesignation(D1, W1, R1, Size12, WorkPriority.None, HostCellSite.Start)], site.Link.PendingDesignations());
        Assert.True(site.Designations.Saved[D1].Pending); // DB に残す

        await site.EnterAsync(W1, Token);

        Assert.IsType<WorkDesignated>(Assert.Single(site.Ledger.Works()).Stage);
        Assert.Equal(
            [new HostWorkEnteredReport(W1, Ld1, HostEntryDesignation.Designated), new HostWorkDesignatedReport(W1, R1, HostDesignator.Host)],
            site.Delivered);
        Assert.Empty(site.Link.PendingDesignations());
        Assert.Equal(HostDesignationStatus.Applied, site.Designations.Saved[D1].Status);
    }

    [Fact]
    public async Task 入庫の前に覚えた指定には期限がなく長く経っても問い合わせで見え入庫したら当たる()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        Assert.Equal(Remembered, await site.Link.DesignateAsync(Designation(D1, W1), Token));

        site.Time.Advance(TimeSpan.FromDays(365)); // 上位が取り消すまで、覚えている
        await site.SettleAsync(Token);

        Assert.Equal([new HostCellPendingDesignation(D1, W1, R1, Size12, WorkPriority.None, HostCellSite.Start)], site.Link.PendingDesignations());
        await site.EnterAsync(W1, Token);
        Assert.IsType<WorkDesignated>(Assert.Single(site.Ledger.Works()).Stage);
    }

    [Fact]
    public async Task 使い終えた指定の覚えは使い終えてから30日で消し同じコマンドIDは新しい指定として受ける()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        Assert.Equal(Remembered, await site.Link.DesignateAsync(Designation(D1, W1), Token));
        site.Time.Advance(TimeSpan.FromDays(100)); // 入庫を待っているあいだは、消さない
        Assert.Equal(HostDesignationCancelResult.Canceled, await site.Link.CancelDesignationAsync(W1, Token)); // ここで使い終える

        site.Time.Advance(HostProgressRules.EndedRetention - TimeSpan.FromSeconds(1));
        Assert.Equal(Remembered, await site.Link.DesignateAsync(Designation(D1, W1), Token)); // まだ覚えている：前の答えを返す
        Assert.Equal(HostDesignationStatus.Canceled, site.Designations.Saved[D1].Status);
        Assert.Empty(site.Link.PendingDesignations());

        site.Time.Advance(TimeSpan.FromSeconds(1)); // ちょうど 30日
        Assert.Equal(Remembered, await site.Link.DesignateAsync(Designation(D1, W1), Token));

        Assert.Equal(HostDesignationStatus.AwaitingEntry, site.Designations.Saved[D1].Status); // 新しい指定として覚えた
        Assert.Equal([new HostCellPendingDesignation(D1, W1, R1, Size12, WorkPriority.None, site.Time.GetUtcNow())], site.Link.PendingDesignations());
    }

    [Fact]
    public async Task 起動のときに使い終えてから30日たった指定の覚えを消す()
    {
        var before = await HostCellSite.CreateAsync(Token);
        await before.Link.DesignateAsync(Designation(D1, W1), Token);
        await before.Link.CancelDesignationAsync(W1, Token);
        before.Time.Advance(HostProgressRules.EndedRetention);
        before.Dispose();

        using var site = await HostCellSite.RestartAsync(before, Token);

        Assert.Empty(site.Designations.Saved);
    }

    [Fact]
    public async Task 入庫の前に覚えた指定は再起動しても残り入庫したら当たる()
    {
        var before = await HostCellSite.CreateAsync(Token);
        Assert.Equal(Remembered, await before.Link.DesignateAsync(Designation(D1, W1, priority: 1), Token));
        before.Dispose();

        using var site = await HostCellSite.RestartAsync(before, Token);
        Assert.Equal(D1, Assert.Single(site.Link.PendingDesignations()).Command);
        Assert.Equal(Remembered, await site.Link.DesignateAsync(Designation(D1, W1, priority: 1), Token)); // 同じコマンド ID には、前の答え

        await site.EnterAsync(W1, Token);

        Assert.Equal(WorkPriority.Rank(1), Assert.IsType<WorkDesignated>(Assert.Single(site.Ledger.Works()).Stage).Priority);
    }

    [Fact]
    public async Task 入庫したときに当てられなかった指定は断ったと報告しワークは指定を待つ()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        Assert.Equal(Remembered, await site.Link.DesignateAsync(Designation(D1, W1, R2), Token)); // R2 は、そのままのワークには形が合わない（入庫するまで、わからない）

        await site.EnterAsync(W1, Token);

        Assert.IsType<AwaitingDesignation>(Assert.Single(site.Ledger.Works()).Stage);
        Assert.Equal(
            [new HostWorkEnteredReport(W1, Ld1, HostEntryDesignation.AwaitingDesignation), new HostDesignationRefusedReport(D1, W1, HostDesignationRefusal.InputFormMismatch)],
            site.Delivered);
        Assert.Empty(site.Link.PendingDesignations()); // 覚えた指定は、使い終わり
        Assert.Equal(HostDesignationStatus.RefusedAtEntry, site.Designations.Saved[D1].Status);

        // 次の指定（新しいコマンド ID）を、その場で当てられる
        Assert.Equal(AppliedNow, await site.Link.DesignateAsync(Designation(D2, W1), Token));
    }

    [Fact]
    public async Task 人が仮のIDを直したら報告し入庫の前に覚えた新しいIDの指定を当てる()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        Assert.Equal(Remembered, await site.Link.DesignateAsync(Designation(D1, W1), Token));
        var entered = await site.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Unreadable, Token);
        await site.Link.OnWorkEnteredAsync(Ld1, entered, Token);
        await site.SettleAsync(Token);
        var temporary = Assert.Single(site.Ledger.Works()).Id;

        await site.Ledger.ReplaceTemporaryIdAsync(temporary, W1, Token);
        await site.SettleAsync(Token);

        Assert.Equal(
            [
                new HostWorkEnteredReport(temporary, Ld1, HostEntryDesignation.AwaitingDesignation),
                new HostWorkRenamedReport(temporary, W1),
                new HostWorkDesignatedReport(W1, R1, HostDesignator.Host),
            ],
            site.Delivered);
        Assert.IsType<WorkDesignated>(Assert.Single(site.Ledger.Works()).Stage);
        Assert.Empty(site.Link.PendingDesignations());
        Assert.Equal(HostDesignationStatus.Applied, site.Designations.Saved[D1].Status);
    }

    [Fact]
    public async Task 仮のIDを直したあとに覚えた指定を当てられなければ断ったと報告する()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        Assert.Equal(Remembered, await site.Link.DesignateAsync(Designation(D1, W1, R2), Token)); // R2 は、そのままのワークには形が合わない
        var entered = await site.Ledger.ReportEnteredAsync(Ld1, ReadWorkId.Unreadable, Token);
        await site.Link.OnWorkEnteredAsync(Ld1, entered, Token);
        var temporary = Assert.Single(site.Ledger.Works()).Id;

        await site.Ledger.ReplaceTemporaryIdAsync(temporary, W1, Token);
        await site.SettleAsync(Token);

        Assert.Equal(new HostDesignationRefusedReport(D1, W1, HostDesignationRefusal.InputFormMismatch), site.Delivered[^1]);
        Assert.IsType<AwaitingDesignation>(Assert.Single(site.Ledger.Works()).Stage);
        Assert.Equal(HostDesignationStatus.RefusedAtEntry, site.Designations.Saved[D1].Status);
    }

    [Fact]
    public async Task 同じコマンドIDの指定には前の答えを返し2度は当てず中身が違えば断る()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        await site.EnterAsync(W1, Token);
        Assert.Equal(AppliedNow, await site.Link.DesignateAsync(Designation(D1, W1), Token));
        await site.SettleAsync(Token);
        var reported = site.Delivered.Count;

        Assert.Equal(AppliedNow, await site.Link.DesignateAsync(Designation(D1, W1), Token));
        Assert.Equal(new HostDesignationRefused(HostDesignationRefusal.CommandIdReused), await site.Link.DesignateAsync(Designation(D1, W1, priority: 3), Token));
        await site.SettleAsync(Token);

        Assert.Equal(reported, site.Delivered.Count); // 報告を重ねない
        Assert.Equal(WorkPriority.None, Assert.IsType<WorkDesignated>(Assert.Single(site.Ledger.Works()).Stage).Priority);
    }

    [Fact]
    public async Task 断った指定は覚えず原因を直してから同じコマンドIDで指定し直せる()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        await site.EnterAsync(W1, Token);

        Assert.Equal(new HostDesignationRefused(HostDesignationRefusal.RecipeNotFound), await site.Link.DesignateAsync(Designation(D1, W1, new RecipeId("R9")), Token));
        Assert.Equal(new HostDesignationRefused(HostDesignationRefusal.SizeNotFound), await site.Link.DesignateAsync(Designation(D1, W1) with { Size = new WorkSizeId("8インチ") }, Token));
        Assert.Equal(new HostDesignationRefused(HostDesignationRefusal.InputFormMismatch), await site.Link.DesignateAsync(Designation(D1, W1, R2), Token)); // ワークの記録が断る
        Assert.Empty(site.Designations.Saved);

        Assert.Equal(AppliedNow, await site.Link.DesignateAsync(Designation(D1, W1), Token));
        Assert.Equal(new HostDesignationRefused(HostDesignationRefusal.AlreadyDesignated), await site.Link.DesignateAsync(Designation(D2, W1), Token));
    }

    [Fact]
    public async Task 入庫の指定をするもとが画面の現場では上位の指定も取り消しも断る()
    {
        using var site = await HostCellSite.CreateAsync(Token, DesignationSource.Screen);
        await site.EnterAsync(W1, Token);

        Assert.Equal(new HostDesignationRefused(HostDesignationRefusal.DesignatedOnScreen), await site.Link.DesignateAsync(Designation(D1, W1), Token));
        Assert.Equal(new HostDesignationRefused(HostDesignationRefusal.DesignatedOnScreen), await site.Link.DesignateAsync(Designation(D2, W2), Token)); // 入庫の前でも
        Assert.Equal(HostDesignationCancelResult.DesignatedOnScreen, await site.Link.CancelDesignationAsync(W1, Token));
        Assert.Empty(site.Link.PendingDesignations());

        // 画面からは指定でき、指定したことは上位へ報告する
        Assert.Equal(HostScreenDesignation.OnScreen, site.Link.ScreenDesignation());
        Assert.Equal(DesignationResult.Designated, await site.Link.DesignateOnScreenAsync(W1, R1, Size12, WorkPriority.None, Token));
        await site.SettleAsync(Token);
        Assert.Equal(new HostWorkDesignatedReport(W1, R1, HostDesignator.Screen), site.Delivered[^1]);

        // 優先度の変更は、もとにかかわらず受ける
        Assert.Equal(HostPriorityChangeResult.Saved, await site.Link.ChangePriorityAsync(W1, WorkPriority.Rank(1), Token));
    }

    // ---- 画面からの指定 ----

    [Fact]
    public async Task 上位が指定する現場では上位とつながっているあいだ画面から指定できず切れているあいだだけ指定できる()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        await site.EnterAsync(W1, Token);
        await site.EnterAsync(W2, Token);

        // つながっている：画面からは指定できない
        Assert.Equal(HostScreenDesignation.ByHost, site.Link.ScreenDesignation());
        Assert.Equal(DesignationResult.DesignatedByUpstream, await site.Link.DesignateOnScreenAsync(W1, R1, Size12, WorkPriority.None, Token));
        Assert.IsType<AwaitingDesignation>(site.Ledger.Works().Single(w => w.Id == W1).Stage);

        // 切れた（報告が届かない）：画面で指定できる。指定したことは、帳面にたまる
        site.Sink.Fail = true;
        await site.EnterAsync(new WorkId("W-3"), Token);
        Assert.Equal(HostReach.Unreachable, site.Link.Reach);
        Assert.Equal(HostScreenDesignation.StandingIn, site.Link.ScreenDesignation());
        Assert.Equal(DesignationResult.Designated, await site.Link.DesignateOnScreenAsync(W1, R1, Size12, WorkPriority.Rank(1), Token));
        await site.SettleAsync(Token);
        Assert.IsType<WorkDesignated>(site.Ledger.Works().Single(w => w.Id == W1).Stage);
        Assert.Contains(new HostWorkDesignatedReport(W1, R1, HostDesignator.Screen), site.PendingReports.Select(r => r.Content));

        // つながったら、ためた報告が順に届き、画面からは、また指定できなくなる
        site.Sink.Fail = false;
        site.Time.Advance(TimeSpan.FromMinutes(1));
        await site.SettleAsync(Token);
        Assert.Equal(HostReach.Reachable, site.Link.Reach);
        Assert.Equal(new HostWorkDesignatedReport(W1, R1, HostDesignator.Screen), site.Delivered[^1]);
        Assert.Equal(DesignationResult.DesignatedByUpstream, await site.Link.DesignateOnScreenAsync(W2, R1, Size12, WorkPriority.None, Token));
    }

    // ---- 取り消しと、優先度の変更 ----

    [Fact]
    public async Task 入庫の前に覚えた指定とまだ運び始めていないワークの指定は取り消せる()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        Assert.Equal(Remembered, await site.Link.DesignateAsync(Designation(D1, W1), Token));

        // 入庫の前に覚えた指定を取り消す：入庫しても、当てない
        Assert.Equal(HostDesignationCancelResult.Canceled, await site.Link.CancelDesignationAsync(W1, Token));
        Assert.Empty(site.Link.PendingDesignations());
        Assert.Equal(HostDesignationCancelResult.NotDesignated, await site.Link.CancelDesignationAsync(W1, Token)); // もう、ない
        await site.EnterAsync(W1, Token);
        Assert.IsType<AwaitingDesignation>(Assert.Single(site.Ledger.Works()).Stage);
        Assert.Equal(HostDesignationCancelResult.NotDesignated, await site.Link.CancelDesignationAsync(W1, Token)); // まだ指定を待っている

        // 入庫したワークの指定を取り消す：指定を待っているに戻り、指定し直せる
        Assert.Equal(AppliedNow, await site.Link.DesignateAsync(Designation(D2, W1), Token));
        Assert.Equal(HostDesignationCancelResult.Canceled, await site.Link.CancelDesignationAsync(W1, Token));
        Assert.IsType<AwaitingDesignation>(Assert.Single(site.Ledger.Works()).Stage);
        Assert.Equal(AppliedNow, await site.Link.DesignateAsync(Designation(new HostCommandId("D-3"), W1), Token));
    }

    [Fact]
    public async Task 運び始めたワークの指定は取り消さない()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        await site.EnterAsync(W1, Token);
        Assert.Equal(AppliedNow, await site.Link.DesignateAsync(Designation(D1, W1), Token));

        // 運ぶ先の知らせを予約した（ワークの搬送計画が、搬送を頼むところ）
        await site.Ledger.ReportDeviceAcceptingAsync(Fr1, Token);
        Assert.Equal(ReservationResult.Reserved, await site.Ledger.ReserveAsync(site.Ledger.Works().Single().Number, WorkAcceptor.Device(Fr1), Token));

        Assert.Equal(HostDesignationCancelResult.AlreadyMoving, await site.Link.CancelDesignationAsync(W1, Token));
        Assert.IsType<WorkDesignated>(Assert.Single(site.Ledger.Works()).Stage);
    }

    [Fact]
    public async Task 優先度の変更は指定の済んだワークだけ受ける()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        await site.EnterAsync(W1, Token);

        Assert.Equal(HostPriorityChangeResult.WorkNotFound, await site.Link.ChangePriorityAsync(W2, WorkPriority.Rank(1), Token));
        Assert.Equal(HostPriorityChangeResult.NotDesignated, await site.Link.ChangePriorityAsync(W1, WorkPriority.Rank(1), Token));
        Assert.Equal(AppliedNow, await site.Link.DesignateAsync(Designation(D1, W1), Token));
        Assert.Equal(HostPriorityChangeResult.Saved, await site.Link.ChangePriorityAsync(W1, WorkPriority.Rank(1), Token));
        Assert.Equal(WorkPriority.Rank(1), Assert.IsType<WorkDesignated>(Assert.Single(site.Ledger.Works()).Stage).Priority);
    }

    // ---- 工程と搬送の報告 ----

    [Fact]
    public async Task 工程を順に加工してローダーへ戻し取り出されるまでを起きた順に報告する()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        await site.EnterAsync(W1, Token);
        Assert.Equal(AppliedNow, await site.Link.DesignateAsync(Designation(D1, W1), Token));

        // 1番めの工程：ローダー → FR0001
        await site.TransferAsync(T1, W1, "loader:LD0001", TransferSide.Load, Token);
        await site.TransferAsync(T1, W1, "device:FR0001", TransferSide.Unload, Token);
        await site.PublishAsync(new TransportCompleted(site.Metadata(T1), T1, WorkTransportRequests.Requester), Token);
        Assert.Equal(ProcessingFinishedResult.Recorded, await site.Ledger.ReportProcessingFinishedAsync(Fr1, W1, Token));
        await site.SettleAsync(Token);

        // 2番めの工程：FR0001 → DC0001
        await site.TransferAsync(T2, W1, "device:FR0001", TransferSide.Load, Token);
        await site.TransferAsync(T2, W1, "device:DC0001", TransferSide.Unload, Token);
        await site.PublishAsync(new TransportCompleted(site.Metadata(T2), T2, WorkTransportRequests.Requester), Token);
        Assert.Equal(ProcessingFinishedResult.Recorded, await site.Ledger.ReportProcessingFinishedAsync(Dc1, W1, Token));
        await site.SettleAsync(Token);

        // 出庫：DC0001 → ローダー。取り出された
        await site.TransferAsync(T3, W1, "device:DC0001", TransferSide.Load, Token);
        await site.TransferAsync(T3, W1, "loader:LD0001", TransferSide.Unload, Token);
        await site.PublishAsync(new TransportCompleted(site.Metadata(T3), T3, WorkTransportRequests.Requester), Token);
        Assert.Equal(TakenOutResult.Removed, await site.Ledger.ReportTakenOutAsync(Ld1, W1, Token));
        await site.SettleAsync(Token);

        Assert.Equal(
            [
                new HostWorkEnteredReport(W1, Ld1, HostEntryDesignation.AwaitingDesignation),
                new HostWorkDesignatedReport(W1, R1, HostDesignator.Host),
                new HostCellTransportReport(1, W1, HostTransportProgress.Loaded),
                new HostWorkLocationReport(W1, AtLoader, HostPlace.Agv),
                new HostCellTransportReport(1, W1, HostTransportProgress.Unloaded),
                new HostWorkLocationReport(W1, HostPlace.Agv, AtFr1),
                new HostProcessStepReport(W1, 1, Fr1, HostStepState.Started),
                new HostCellTransportReport(1, W1, HostTransportProgress.Completed),
                new HostProcessStepReport(W1, 1, Fr1, HostStepState.Finished),
                new HostCellTransportReport(2, W1, HostTransportProgress.Loaded),
                new HostWorkLocationReport(W1, AtFr1, HostPlace.Agv),
                new HostCellTransportReport(2, W1, HostTransportProgress.Unloaded),
                new HostWorkLocationReport(W1, HostPlace.Agv, AtDc1),
                new HostProcessStepReport(W1, 2, Dc1, HostStepState.Started),
                new HostCellTransportReport(2, W1, HostTransportProgress.Completed),
                new HostProcessStepReport(W1, 2, Dc1, HostStepState.Finished),
                new HostCellTransportReport(3, W1, HostTransportProgress.Loaded),
                new HostWorkLocationReport(W1, AtDc1, HostPlace.Agv),
                new HostCellTransportReport(3, W1, HostTransportProgress.Unloaded),
                new HostWorkLocationReport(W1, HostPlace.Agv, AtLoader),
                new HostWorkReadyToExitReport(W1, Ld1),
                new HostCellTransportReport(3, W1, HostTransportProgress.Completed),
                new HostWorkLocationReport(W1, AtLoader, HostPlace.Outside),
                new HostWorkTakenOutReport(W1),
            ],
            site.Delivered);
        Assert.Equal(Enumerable.Range(1, 24).Select(i => (long)i), site.Sink.Received.Select(r => r.Sequence)); // 連番どおり
    }

    [Fact]
    public async Task 積む前に終わった搬送とほかの要求元の搬送は報告せず同じ知らせが重なっても報告を重ねない()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        await site.EnterAsync(W1, Token);
        Assert.Equal(AppliedNow, await site.Link.DesignateAsync(Designation(D1, W1), Token));
        await site.SettleAsync(Token);
        var before = site.Delivered.Count;

        // 積む前に取りやめた搬送（上位へ、何も報告していない）と、消耗品の搬送
        await site.PublishAsync(new TransportCanceledBeforeAssignment(site.Metadata(T1), T1, WorkTransportRequests.Requester), Token);
        await site.PublishAsync(new TransportInterrupted(site.Metadata(T2), T2, WorkTransportRequests.Requester), Token);
        await site.PublishAsync(new TransportCompleted(site.Metadata(T3), T3, "consumables"), Token);
        Assert.Equal(before, site.Delivered.Count);

        // 積んだあとに中断した搬送は、同じ搬送の番号とワークの ID で報告する。同じ知らせがもう一度届いても、重ねない
        await site.TransferAsync(T1, W1, "loader:LD0001", TransferSide.Load, Token);
        var interrupted = new TransportInterrupted(site.Metadata(T1), T1, WorkTransportRequests.Requester);
        await site.PublishAsync(interrupted, Token);
        await site.PublishAsync(interrupted, Token);

        Assert.Equal(
            [new HostCellTransportReport(1, W1, HostTransportProgress.Loaded), new HostWorkLocationReport(W1, AtLoader, HostPlace.Agv), new HostCellTransportReport(1, W1, HostTransportProgress.Interrupted)],
            site.Delivered.Skip(before));
    }

    [Fact]
    public async Task AGVの警報と受け渡しの警報と要確認になったワークを警報として報告する()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        await site.EnterAsync(W1, Token);
        Assert.Equal(AppliedNow, await site.Link.DesignateAsync(Designation(D1, W1), Token));
        var agv = new AgvSerialNumber("AG0001");

        await site.PublishAsync(new AgvFaulted(site.Metadata(T1), agv), Token);
        await site.PublishAsync(new TransferOverdue(site.Metadata(T1), T1, WorkTransportRequests.Requester, agv, "loader:LD0001", TransferSide.Load, TimeSpan.FromSeconds(60)), Token);
        await site.PublishAsync(new TransferOverdue(site.Metadata(T2), T2, "consumables", agv, "device:FR0001", TransferSide.Load, TimeSpan.FromSeconds(60)), Token); // 消耗品の搬送は、報告しない

        // 装置が、加工のリクエストを断った：要確認
        site.Partners.RefuseProcessing = true;
        await site.TransferAsync(T1, W1, "loader:LD0001", TransferSide.Load, Token);
        await site.TransferAsync(T1, W1, "device:FR0001", TransferSide.Unload, Token);

        var alarms = site.Delivered.OfType<HostAlarmReport>().ToArray();
        Assert.Equal([HostAlarm.AgvError, HostAlarm.TransferOverdue, HostAlarm.WorkNeedsCheck], alarms.Select(a => a.Alarm));
        Assert.Contains("搬送 1", alarms[1].Detail, StringComparison.Ordinal);
        Assert.Contains("W-1", alarms[2].Detail, StringComparison.Ordinal);
    }

    // ---- 運転のスタートと停止 ----

    [Fact]
    public async Task 起動のときの停止は人が止めたものとして扱い上位からはスタートできない()
    {
        using var site = await HostCellSite.CreateAsync(Token);

        Assert.Equal(new HostCellStatus(HostOperationHold.StoppedByPerson), site.Link.Status());
        Assert.Equal(HostStartResult.StoppedByPerson, await site.Link.StartOperationAsync(Token));
        Assert.Equal(0, site.Operation.Starts);
        Assert.False(site.Operation.IsRunning);
    }

    [Fact]
    public async Task 上位が止めたものは上位からスタートでき人が画面で止めたものは上位からはスタートできない()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        await site.StartOnScreenAsync(Token); // 人が、画面でスタートした
        Assert.Equal(HostOperationHold.Running, site.Link.Hold);

        // 上位が止める：停止を報告する。上位からスタートできる
        await site.Link.StopOperationAsync(Token);
        await site.SettleAsync(Token);
        Assert.Equal(HostOperationHold.StoppedByHost, site.Link.Hold);
        Assert.Equal([new HostOperationReport(HostOperationState.Started), new HostOperationReport(HostOperationState.Stopped)], site.Delivered);
        Assert.Equal(HostStartResult.Accepted, await site.Link.StartOperationAsync(Token));
        await site.SettleAsync(Token);
        Assert.Equal(HostOperationHold.Running, site.Link.Hold);

        // 人が画面で止める：上位からは、スタートできない
        site.Operation.IsRunning = false;
        await site.Link.NoticeStoppedOnScreenAsync(wasRunning: true, Token);
        await site.SettleAsync(Token);
        Assert.Equal(HostOperationHold.StoppedByPerson, site.Link.Hold);
        Assert.Equal(2, site.Delivered.OfType<HostOperationReport>().Count(r => r.State == HostOperationState.Stopped));
        Assert.Equal(HostStartResult.StoppedByPerson, await site.Link.StartOperationAsync(Token));
        Assert.False(site.Operation.IsRunning);

        // 人が止めたあとに上位が停止を頼んでも、人が止めたまま（報告も重ねない）
        await site.Link.StopOperationAsync(Token);
        await site.SettleAsync(Token);
        Assert.Equal(HostOperationHold.StoppedByPerson, site.Link.Hold);
        Assert.Equal(
            [HostOperationState.Started, HostOperationState.Stopped, HostOperationState.Started, HostOperationState.Stopped],
            site.Delivered.OfType<HostOperationReport>().Select(r => r.State));
    }

    [Fact]
    public async Task 上位が止めたあとに人が画面で停止を押したら人が止めたものになる()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        await site.StartOnScreenAsync(Token);
        await site.Link.StopOperationAsync(Token);

        await site.Link.NoticeStoppedOnScreenAsync(wasRunning: false, Token);
        await site.SettleAsync(Token);

        Assert.Equal(HostOperationHold.StoppedByPerson, site.Link.Hold);
        Assert.Equal(HostStartResult.StoppedByPerson, await site.Link.StartOperationAsync(Token));
        Assert.Single(site.Delivered.OfType<HostOperationReport>(), r => r.State == HostOperationState.Stopped); // もう停止だったので、停止の報告は重ねない
    }

    [Fact]
    public async Task 上位からのスタートも画面のスタートと同じ確かめを通りスタートは配車の知らせで報告する()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        await site.StartOnScreenAsync(Token);
        await site.Link.StopOperationAsync(Token);

        site.Operation.NextStart = HostStartResult.MapNotPublished;
        Assert.Equal(HostStartResult.MapNotPublished, await site.Link.StartOperationAsync(Token));
        Assert.Equal(HostOperationHold.StoppedByHost, site.Link.Hold);

        site.Operation.NextStart = HostStartResult.Accepted;
        Assert.Equal(HostStartResult.Accepted, await site.Link.StartOperationAsync(Token));
        await site.SettleAsync(Token); // 配車が、スタートを知らせる

        Assert.Equal(
            [HostOperationState.Started, HostOperationState.Stopped, HostOperationState.Started],
            site.Delivered.OfType<HostOperationReport>().Select(r => r.State));
    }

    [Fact]
    public async Task スタートの知らせが届く前に停止になってもスタートと停止を起きた順に1回ずつ報告する()
    {
        using var site = await HostCellSite.CreateAsync(Token);

        // 人が画面でスタートした（配車の知らせは、まだ届いていない）すぐあとに、上位が止めた
        Assert.Equal(HostStartResult.Accepted, await site.Operation.StartAsync(Token));
        await site.Link.StopOperationAsync(Token);
        await site.SettleAsync(Token); // 遅れて届いた、スタートの知らせ
        Assert.Equal([new HostOperationReport(HostOperationState.Started), new HostOperationReport(HostOperationState.Stopped)], site.Delivered);

        // 次のスタートは、知らせが届いたときに報告する
        Assert.Equal(HostStartResult.Accepted, await site.Link.StartOperationAsync(Token));
        await site.SettleAsync(Token);
        Assert.Equal(
            [new HostOperationReport(HostOperationState.Started), new HostOperationReport(HostOperationState.Stopped), new HostOperationReport(HostOperationState.Started)],
            site.Delivered);
    }

    // ---- 問い合わせ ----

    [Fact]
    public async Task ワークの一覧と装置の様子とAGVの一覧と全体の状態を答える()
    {
        using var site = await HostCellSite.CreateAsync(Token);
        await site.EnterAsync(W1, Token);
        await site.EnterAsync(W2, Token);
        Assert.Equal(AppliedNow, await site.Link.DesignateAsync(Designation(D1, W1, priority: 3), Token));
        await site.Ledger.ReportDeviceAcceptingAsync(Dc1, Token);
        await site.TransferAsync(T1, W1, "loader:LD0001", TransferSide.Load, Token);
        await site.TransferAsync(T1, W1, "device:FR0001", TransferSide.Unload, Token);

        Assert.Equal(
            [
                new HostCellWork(W1, AtFr1, HostCellWorkState.Processing, new HostCellDesignated(R1, Size12, WorkPriority.Rank(3), 0, 2)),
                new HostCellWork(W2, AtLoader, HostCellWorkState.AwaitingDesignation, HostCellRecipeProgress.NotDesignated),
            ],
            site.Link.Works());
        var devices = site.Link.Devices();
        Assert.Equal([Dc1, Fr1], devices.Select(d => d.Device));
        Assert.Equal((true, 0), (devices[0].Accepting, devices[0].Works.Count));
        Assert.Equal((false, W1), (devices[1].Accepting, Assert.Single(devices[1].Works)));
        Assert.Empty(site.Link.Agvs());
        Assert.Equal(new HostCellStatus(HostOperationHold.StoppedByPerson), site.Link.Status());
    }
}
