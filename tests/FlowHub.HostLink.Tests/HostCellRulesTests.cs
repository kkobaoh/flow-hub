using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// セルとしての窓口の判断の表（docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）：
/// 入庫の指定を受けるか断るか、入庫の前の指定を当てた結果、指定の取り消し、画面からの指定、運転のスタートと停止、出来事を報告にする決まり。
/// </summary>
public sealed class HostCellRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 9, 0, 0, TimeSpan.Zero);
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly DeviceSerialNumber Fr1 = new("FR0001");
    private static readonly DeviceSerialNumber Dc1 = new("DC0001");
    private static readonly WorkId W1 = new("W-1");
    private static readonly HostCommandId C1 = new("D-1");
    private static readonly RecipeId R1 = new("R1");
    private static readonly WorkSizeId Size12 = new("12インチ");
    private static readonly Recipe Recipe1 = new(R1, [new RecipeStep([new RecipeStepDevice(Fr1, new DeviceDataName("d-1"))]), new RecipeStep([new RecipeStepDevice(Dc1, new DeviceDataName("d-2"))])]);

    private static HostDesignationRequest Request(string command = "D-1", string work = "W-1", string recipe = "R1", string size = "12インチ", int? priority = null) =>
        new(new HostCommandId(command), new WorkId(work), new RecipeId(recipe), new WorkSizeId(size), priority is { } rank ? WorkPriority.Rank(rank) : WorkPriority.None);

    private static WorkRecord Work(WorkStage stage, WorkLocation? location = null) =>
        new(new WorkNumber(1), W1, WorkForm.Bare, location ?? new OnLoader(Ld1), WorkEntrySource.Loader(Ld1), Now, Now, stage);

    /// <summary>入庫したばかりの（指定を待っている）ワークの記録。</summary>
    private static Task<WorkRecord> EnteredAsync() => HostCellTestWorks.AwaitingAsync(W1, Ld1, Now, TestContext.Current.CancellationToken);

    private static WorkDesignated Designated(int completed = 0) => new WorkDesignated(Recipe1, Size12, WorkPriority.None, completed);

    private static HostDesignationFacts Facts(
        HostDesignation? previous = null, WorkRecord? record = null, HostDesignation? pendingForWork = null, DesignationSource source = DesignationSource.Upstream) =>
        new(previous, record, pendingForWork, source, [R1], [Size12]);

    private static HostDesignation Remembered(HostDesignationRequest request, HostDesignationStatus status = HostDesignationStatus.AwaitingEntry) =>
        new(request, status == HostDesignationStatus.Applied ? HostDesignationState.Designated : HostDesignationState.AwaitingEntry, status, Now);

    // ---- 入庫の指定を受けるか断るか ----

    [Fact]
    public async Task 入庫しているワークへの指定はその場で当てまだ入庫していないIDの指定は覚える()
    {
        Assert.IsType<HostDesignationDecision.Apply>(HostDesignationRules.Decide(Request(), Facts(record: await EnteredAsync())));
        var remember = Assert.IsType<HostDesignationDecision.Remember>(HostDesignationRules.Decide(Request(), Facts()));
        Assert.Contains("入庫", remember.Why, StringComparison.Ordinal);
    }

    [Fact]
    public void 同じコマンドIDで同じ中身なら前の答えを返し中身が違えば断る()
    {
        var previous = Remembered(Request(priority: 2), HostDesignationStatus.Applied);

        var replay = Assert.IsType<HostDesignationDecision.Replay>(HostDesignationRules.Decide(Request(priority: 2), Facts(previous, Work(Designated()))));
        Assert.Equal(new HostDesignationAccepted(HostDesignationState.Designated), replay.Answer);
        Assert.Equal(HostDesignationRefusal.CommandIdReused, RefusalOf(Request(priority: 3), Facts(previous)));
        Assert.Equal(HostDesignationRefusal.CommandIdReused, RefusalOf(Request(recipe: "R2"), Facts(previous)));
        Assert.Equal(HostDesignationRefusal.CommandIdReused, RefusalOf(Request(work: "W-2", priority: 2), Facts(previous)));

        // 取り消した指定・入庫のときに当てられなかった指定にも、同じコマンド ID・同じ中身なら、前の答えを返す（2度当てない）
        var canceled = Remembered(Request(), HostDesignationStatus.Canceled);
        Assert.Equal(new HostDesignationAccepted(HostDesignationState.AwaitingEntry), Assert.IsType<HostDesignationDecision.Replay>(HostDesignationRules.Decide(Request(), Facts(canceled))).Answer);
    }

    [Fact]
    public void 指定はコマンドIDの重なり画面で指定する現場知らないレシピ知らないサイズもう指定してあるの順に断る()
    {
        var designated = Work(Designated());
        var otherPending = Remembered(Request(command: "D-0"));

        Assert.Equal(HostDesignationRefusal.DesignatedOnScreen, RefusalOf(Request(recipe: "R9"), Facts(record: designated, source: DesignationSource.Screen)));
        Assert.Equal(HostDesignationRefusal.RecipeNotFound, RefusalOf(Request(recipe: "R9", size: "8インチ"), Facts(record: designated)));
        Assert.Equal(HostDesignationRefusal.SizeNotFound, RefusalOf(Request(size: "8インチ"), Facts(record: designated)));
        Assert.Equal(HostDesignationRefusal.AlreadyDesignated, RefusalOf(Request(), Facts(record: designated)));
        Assert.Equal(HostDesignationRefusal.AlreadyDesignated, RefusalOf(Request(), Facts(pendingForWork: otherPending))); // 入庫の前に覚えた、ほかのコマンド ID の指定がある
    }

    [Fact]
    public async Task 仮のIDのワークへの指定は断る()
    {
        var temporary = await EnteredAsync() with { Origin = WorkIdOrigin.Temporary };

        Assert.Equal(HostDesignationRefusal.TemporaryWorkId, RefusalOf(Request(), Facts(record: temporary)));
        Assert.Equal(HostDesignationRefusal.SizeNotFound, RefusalOf(Request(size: "8インチ"), Facts(record: temporary))); // サイズの確かめのあと
        Assert.Equal(HostDesignationRefusal.AlreadyDesignated, RefusalOf(Request(), Facts(record: temporary with { Stage = Designated() }))); // もう指定してあるのが先
    }

    private static HostDesignationRefusal RefusalOf(HostDesignationRequest request, HostDesignationFacts facts)
    {
        var refuse = Assert.IsType<HostDesignationDecision.Refuse>(HostDesignationRules.Decide(request, facts));
        Assert.False(string.IsNullOrWhiteSpace(refuse.Why));
        return refuse.Reason;
    }

    [Theory]
    [InlineData(DesignationResult.AlreadyDesignated, HostDesignationRefusal.AlreadyDesignated)]
    [InlineData(DesignationResult.RecipeNotFound, HostDesignationRefusal.RecipeNotFound)]
    [InlineData(DesignationResult.SizeNotFound, HostDesignationRefusal.SizeNotFound)]
    [InlineData(DesignationResult.InputFormMismatch, HostDesignationRefusal.InputFormMismatch)]
    [InlineData(DesignationResult.OutputFormMismatch, HostDesignationRefusal.OutputFormMismatch)]
    [InlineData(DesignationResult.EntrySourceNotLoader, HostDesignationRefusal.EntrySourceNotLoader)]
    [InlineData(DesignationResult.DesignatedOnScreen, HostDesignationRefusal.DesignatedOnScreen)]
    public void ワークの記録が指定を断ったわけを通信の言葉にする(DesignationResult result, HostDesignationRefusal expected)
    {
        Assert.Equal(expected, HostDesignationRules.RefusalOf(result));
    }

    [Fact]
    public void 断りでない結果と上位の側からは起きない結果は断るわけにできない()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => HostDesignationRules.RefusalOf(DesignationResult.Designated));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostDesignationRules.RefusalOf(DesignationResult.WorkNotFound));
        Assert.Throws<ArgumentOutOfRangeException>(() => HostDesignationRules.RefusalOf(DesignationResult.DesignatedByUpstream));
    }

    // ---- 指定の取り消し ----

    [Fact]
    public void 指定の取り消しは画面で指定する現場では断り覚えた指定があれば捨てなければワークの指定を取り消す()
    {
        var pending = Remembered(Request());

        Assert.IsType<HostCancelDecision.Refuse>(HostDesignationRules.DecideCancel(DesignationSource.Screen, pending));
        Assert.Equal(pending, Assert.IsType<HostCancelDecision.DropRemembered>(HostDesignationRules.DecideCancel(DesignationSource.Upstream, pending)).Designation);
        Assert.IsType<HostCancelDecision.Withdraw>(HostDesignationRules.DecideCancel(DesignationSource.Upstream, pendingForWork: null));
    }

    [Theory]
    [InlineData(DesignationWithdrawal.Withdrawn, HostDesignationCancelResult.Canceled)]
    [InlineData(DesignationWithdrawal.WorkNotFound, HostDesignationCancelResult.NotDesignated)]
    [InlineData(DesignationWithdrawal.NotDesignated, HostDesignationCancelResult.NotDesignated)]
    [InlineData(DesignationWithdrawal.AlreadyMoving, HostDesignationCancelResult.AlreadyMoving)]
    public void ワークの記録の取り消しの結果を通信の言葉にする(DesignationWithdrawal result, HostDesignationCancelResult expected)
    {
        Assert.Equal(expected, HostDesignationRules.CancelResultOf(result));
    }

    // ---- 画面からの指定 ----

    [Theory]
    [InlineData(DesignationSource.Screen, HostCellConnection.NoHost, HostScreenDesignation.OnScreen)]
    [InlineData(DesignationSource.Screen, HostCellConnection.Connected, HostScreenDesignation.OnScreen)]
    [InlineData(DesignationSource.Screen, HostCellConnection.Disconnected, HostScreenDesignation.OnScreen)]
    [InlineData(DesignationSource.Upstream, HostCellConnection.Connected, HostScreenDesignation.LeftToHost)]
    [InlineData(DesignationSource.Upstream, HostCellConnection.Disconnected, HostScreenDesignation.StandingIn)] // 上位との通信が切れているあいだだけ、画面で指定できる
    [InlineData(DesignationSource.Upstream, HostCellConnection.NoHost, HostScreenDesignation.StandingIn)] // 上位とつながない設定なのに「上位」：だれも指定できなくなるので、画面で指定できる
    [InlineData(DesignationSource.Screen, HostCellConnection.Unconfirmed, HostScreenDesignation.OnScreen)]
    [InlineData(DesignationSource.Upstream, HostCellConnection.Unconfirmed, HostScreenDesignation.LeftToHost)] // 起動してすぐの、まだわからないあいだは、切れているとみなさない（画面で指定できるようにしない）
    public void 画面から指定できるかは入庫の指定をするもとと上位との通信の様子で決まる(DesignationSource source, HostCellConnection connection, HostScreenDesignation expected)
    {
        Assert.Equal(expected, HostScreenDesignationRules.Decide(source, connection));
    }

    // ---- 運転のスタートと停止 ----

    [Fact]
    public void 人が止めたものは上位からはスタートできず上位が止めたものはスタートできる()
    {
        Assert.Equal(HostStartResult.StoppedByPerson, Assert.IsType<HostStartDecision.Refuse>(HostOperationRules.DecideHostStart(HostOperationHold.StoppedByPerson)).Result);
        Assert.IsType<HostStartDecision.Accept>(HostOperationRules.DecideHostStart(HostOperationHold.StoppedByHost));
        Assert.IsType<HostStartDecision.Accept>(HostOperationRules.DecideHostStart(HostOperationHold.Running)); // もうスタートなら、そのまま
    }

    [Theory]
    [InlineData(HostOperationHold.Running, false, HostOperationHold.StoppedByHost)]
    [InlineData(HostOperationHold.Running, true, HostOperationHold.StoppedByPerson)]
    [InlineData(HostOperationHold.StoppedByHost, true, HostOperationHold.StoppedByPerson)] // 上位が止めたあとに人が停止を押したら、人が止めたものにする
    [InlineData(HostOperationHold.StoppedByPerson, false, HostOperationHold.StoppedByPerson)] // 人が止めたものは、上位が停止を頼んでも、人が止めたまま
    [InlineData(HostOperationHold.StoppedByHost, false, HostOperationHold.StoppedByHost)]
    [InlineData(HostOperationHold.StoppedByPerson, true, HostOperationHold.StoppedByPerson)]
    public void 停止にしたらだれが止めたかを覚える(HostOperationHold before, bool byPerson, HostOperationHold expected)
    {
        Assert.Equal(expected, HostOperationRules.AfterStop(before, byPerson ? HostStopper.Person : HostStopper.Host));
    }

    [Fact]
    public void 今の運転状態は動いていればスタートで止まっていれば最後に止めた者()
    {
        Assert.Equal(HostOperationHold.Running, HostOperationRules.HoldOf(running: true, HostOperationHold.StoppedByHost));
        Assert.Equal(HostOperationHold.StoppedByHost, HostOperationRules.HoldOf(running: false, HostOperationHold.StoppedByHost));
        Assert.Equal(HostOperationHold.StoppedByPerson, HostOperationRules.HoldOf(running: false, HostOperationHold.StoppedByPerson));
        Assert.Equal(HostOperationHold.StoppedByPerson, HostOperationRules.HoldOf(running: false, HostOperationHold.Running)); // だれが止めたか覚えていなければ、安全側で、人
    }

    // ---- 出来事を報告にする ----

    [Fact]
    public void 積んだら搬送の様子と所在の変化を報告する()
    {
        var reports = HostCellReports.OfMove(W1, new OnLoader(Ld1), new InAgv(new TransportId(7)), Designated());

        Assert.Equal(
            [new HostCellTransportReport(7, W1, HostTransportProgress.Loaded), new HostWorkLocationReport(W1, HostWorkPlace.Of(WorkAcceptor.Loader(Ld1)), HostWorkPlace.Agv)],
            reports);
    }

    [Fact]
    public void 装置に降ろしたら搬送の様子と所在の変化と工程が始まったことを報告する()
    {
        var reports = HostCellReports.OfMove(W1, new InAgv(new TransportId(7)), new OnDevice(Dc1, DeviceWorkPhase.Processing), Designated(completed: 1));

        Assert.Equal(
            [
                new HostCellTransportReport(7, W1, HostTransportProgress.Unloaded),
                new HostWorkLocationReport(W1, HostWorkPlace.Agv, HostWorkPlace.Of(WorkAcceptor.Device(Dc1))),
                new HostProcessStepReport(W1, 2, Dc1, HostStepState.Started), // 終わった工程が 1 つなので、2番めの工程
            ],
            reports);
    }

    [Fact]
    public void 加工が終わったら工程が終わったことだけを報告する()
    {
        // 所在（装置の上）は変わらない。終わった工程の数は、もう進んでいる
        var reports = HostCellReports.OfMove(W1, new OnDevice(Fr1, DeviceWorkPhase.Processing), new OnDevice(Fr1, DeviceWorkPhase.Finished), Designated(completed: 1));

        Assert.Equal([new HostProcessStepReport(W1, 1, Fr1, HostStepState.Finished)], reports);
    }

    [Fact]
    public void すべての工程を終えてローダーへ降ろしたら出庫できると報告する()
    {
        var reports = HostCellReports.OfMove(W1, new InAgv(new TransportId(9)), new OnLoader(Ld1), Designated(completed: 2));

        Assert.Equal(
            [
                new HostCellTransportReport(9, W1, HostTransportProgress.Unloaded),
                new HostWorkLocationReport(W1, HostWorkPlace.Agv, HostWorkPlace.Of(WorkAcceptor.Loader(Ld1))),
                new HostWorkReadyToExitReport(W1, Ld1),
            ],
            reports);
    }

    [Fact]
    public void 要確認と所在不明になったら警報にする()
    {
        var needsCheck = HostCellReports.OfMove(W1, new OnDevice(Fr1, DeviceWorkPhase.Processing), new OnDevice(Fr1, DeviceWorkPhase.NeedsCheck), Designated());
        var lost = HostCellReports.OfMove(W1, new InAgv(new TransportId(3)), new WorkLocationUnknown(WorkLostReason.TransferInterrupted), Designated());

        var alarm = Assert.IsType<HostAlarmReport>(Assert.Single(needsCheck));
        Assert.Equal(HostAlarm.WorkNeedsCheck, alarm.Alarm);
        Assert.Contains("W-1", alarm.Detail, StringComparison.Ordinal);
        Assert.Contains("FR0001", alarm.Detail, StringComparison.Ordinal);
        Assert.Equal(new HostWorkLocationReport(W1, HostWorkPlace.Agv, HostWorkPlace.Unknown), lost[0]); // 降ろしてはいないので、搬送の様子は報告しない
        Assert.Equal(HostAlarm.WorkLost, Assert.IsType<HostAlarmReport>(lost[1]).Alarm);
        Assert.Equal(2, lost.Count);
    }

    [Fact]
    public async Task 指定していないワークの動きと工程でない動きは工程を報告しない()
    {
        var awaiting = (await EnteredAsync()).Stage;

        // 人が所在を直した（所在不明 → 装置の上で加工中）：工程が始まったとは報告しない
        var corrected = HostCellReports.OfMove(W1, new WorkLocationUnknown(WorkLostReason.IdMismatch), new OnDevice(Fr1, DeviceWorkPhase.Processing), Designated());
        Assert.Equal([new HostWorkLocationReport(W1, HostWorkPlace.Unknown, HostWorkPlace.Of(WorkAcceptor.Device(Fr1)))], corrected);

        // 要確認から、加工のリクエストを出し直して加工中に戻った：何も報告しない
        Assert.Empty(HostCellReports.OfMove(W1, new OnDevice(Fr1, DeviceWorkPhase.NeedsCheck), new OnDevice(Fr1, DeviceWorkPhase.Processing), Designated()));

        // 指定を待っているワーク（レシピがない）は、工程を報告しない
        Assert.Equal(
            [new HostCellTransportReport(7, W1, HostTransportProgress.Unloaded), new HostWorkLocationReport(W1, HostWorkPlace.Agv, HostWorkPlace.Of(WorkAcceptor.Device(Fr1)))],
            HostCellReports.OfMove(W1, new InAgv(new TransportId(7)), new OnDevice(Fr1, DeviceWorkPhase.Processing), awaiting));
    }

    [Theory]
    [InlineData("loader", 0, HostCellWorkState.WaitingForTransport)]
    [InlineData("loader", 2, HostCellWorkState.ReadyToExit)]
    [InlineData("agv", 0, HostCellWorkState.InTransport)]
    [InlineData("processing", 0, HostCellWorkState.Processing)]
    [InlineData("finished", 1, HostCellWorkState.ProcessingFinished)]
    [InlineData("needsCheck", 0, HostCellWorkState.NeedsCheck)]
    [InlineData("lost", 0, HostCellWorkState.Lost)]
    public void ワークの様子は所在と進み具合から決める(string where, int completed, HostCellWorkState expected)
    {
        WorkLocation location = where switch
        {
            "loader" => new OnLoader(Ld1),
            "agv" => new InAgv(new TransportId(1)),
            "processing" => new OnDevice(Fr1, DeviceWorkPhase.Processing),
            "finished" => new OnDevice(Fr1, DeviceWorkPhase.Finished),
            "needsCheck" => new OnDevice(Fr1, DeviceWorkPhase.NeedsCheck),
            _ => new WorkLocationUnknown(WorkLostReason.IdMismatch),
        };

        var work = HostCellReports.WorkOf(Work(Designated(completed), location));

        Assert.Equal(expected, work.State);
        Assert.Equal(new HostCellDesignated(R1, Size12, WorkPriority.None, completed, 2), work.Recipe);
        Assert.Equal(HostWorkPlace.Of(location), work.Place);
    }

    [Fact]
    public async Task 指定を待っているワークの様子は指定を待っている()
    {
        var work = HostCellReports.WorkOf(await EnteredAsync());

        Assert.Equal((HostCellWorkState.AwaitingDesignation, HostCellRecipeProgress.NotDesignated), (work.State, work.Recipe));
    }

    [Fact]
    public void セルの中の搬送で報告しない進み具合と工程の番号の誤りは作れない()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostCellTransportReport(1, W1, HostTransportProgress.Accepted));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostCellTransportReport(1, W1, HostTransportProgress.Waiting));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostCellTransportReport(0, W1, HostTransportProgress.Loaded));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HostProcessStepReport(W1, 0, Fr1, HostStepState.Started));
    }
}
