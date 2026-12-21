using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Domain;

// セルとしての窓口の判断（docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）。副作用のない計算。

/// <summary>受けた指定が、今どうなっているか。</summary>
internal enum HostDesignationStatus
{
    /// <summary>入庫を待って、覚えている（まだ当てていない）。</summary>
    AwaitingEntry,

    /// <summary>ワークに当てた。</summary>
    Applied,

    /// <summary>上位が取り消した（入庫の前に）。</summary>
    Canceled,

    /// <summary>入庫したときに、当てられなかった（「指定を断った」と報告した）。</summary>
    RefusedAtEntry,
}

/// <summary>
/// 受けた指定の覚え（コマンド ID ごと。断った指定は覚えない）。同じコマンド ID の指定に、前の答えを返すために、使い終えたあとも残す。
/// </summary>
/// <param name="Answered">受けたときに返した答え（その場で当てたか、入庫を待って覚えたか）。</param>
/// <param name="Status">今の様子。</param>
/// <param name="ReceivedAt">受けた時刻。</param>
internal sealed record HostDesignation(HostDesignationRequest Request, HostDesignationState Answered, HostDesignationStatus Status, DateTimeOffset ReceivedAt)
{
    /// <summary>入庫を待っているか（まだ当てていない）。</summary>
    public bool Pending => Status == HostDesignationStatus.AwaitingEntry;

    /// <summary>今の様子にした時刻（受けたときは、受けた時刻）。使い終えた指定なら、使い終えた時刻（覚えを消す期間を、ここから数える。2026-12-21）。</summary>
    public DateTimeOffset StatusAt { get; init; } = ReceivedAt;

    /// <summary>使い終えた（当てた、上位が取り消した、入庫のときに当てられなかった）。</summary>
    /// <exception cref="ArgumentException">入庫を待つ様子を渡したとき（使い終えていない）。</exception>
    public HostDesignation Close(HostDesignationStatus status, DateTimeOffset at) => status == HostDesignationStatus.AwaitingEntry
        ? throw new ArgumentException("入庫を待つ様子は、使い終えた様子ではありません。", nameof(status))
        : this with { Status = status, StatusAt = at };

    /// <summary>受けたときに返した答え。</summary>
    public HostDesignationAccepted Answer => new(Answered);
}

/// <summary>入庫の指定を判断するのに使う、今の様子。</summary>
/// <param name="Previous">同じコマンド ID の、受けた指定の覚え。</param>
/// <param name="Record">そのワークの記録（まだ入庫していなければ null）。</param>
/// <param name="PendingForWork">そのワークの、入庫を待って覚えている指定（どのコマンド ID のものでも）。</param>
/// <param name="Source">入庫の指定をするもと（画面か上位か）。</param>
/// <param name="Recipes">登録してあるレシピの名前。</param>
/// <param name="Sizes">登録してあるサイズ。</param>
internal sealed record HostDesignationFacts(
    HostDesignation? Previous,
    WorkRecord? Record,
    HostDesignation? PendingForWork,
    DesignationSource Source,
    IReadOnlyCollection<RecipeId> Recipes,
    IReadOnlyCollection<WorkSizeId> Sizes);

/// <summary>入庫の指定の判断。</summary>
/// <param name="Why">判断のわけ（ログに残す）。</param>
internal abstract record HostDesignationDecision(string Why)
{
    /// <summary>同じコマンド ID・同じ中身の指定を、もう受けている。前の答えを返す（2度当てない）。</summary>
    public sealed record Replay(HostDesignationAccepted Answer, string Why) : HostDesignationDecision(Why);

    /// <summary>断る。</summary>
    public sealed record Refuse(HostDesignationRefusal Reason, string Why) : HostDesignationDecision(Why);

    /// <summary>入庫しているワークに、その場で当てる（形の確かめは、ワークの記録がする）。</summary>
    public sealed record Apply(string Why) : HostDesignationDecision(Why);

    /// <summary>まだ入庫していない ID なので、覚える（入庫したら当てる）。</summary>
    public sealed record Remember(string Why) : HostDesignationDecision(Why);
}

/// <summary>指定の取り消しの判断。</summary>
internal abstract record HostCancelDecision(string Why)
{
    /// <summary>断る（この現場では、画面で指定する）。</summary>
    public sealed record Refuse(HostDesignationCancelResult Result, string Why) : HostCancelDecision(Why);

    /// <summary>入庫を待って覚えている指定を、捨てる。</summary>
    public sealed record DropRemembered(HostDesignation Designation, string Why) : HostCancelDecision(Why);

    /// <summary>ワークの記録に、指定の取り消しを頼む（まだ運び始めていなければ、取り消せる）。</summary>
    public sealed record Withdraw(string Why) : HostCancelDecision(Why);
}

/// <summary>入庫の指定と、その取り消しの判断。</summary>
internal static class HostDesignationRules
{
    /// <summary>
    /// 入庫の指定を、受けるか断るか。確かめる順は、同じコマンド ID の覚え（同じ中身なら前の答え、違えば断る）、入庫の指定をするもと（「画面」なら断る）、
    /// レシピがあるか、サイズがあるか、もう指定してあるか（指定の済んだワーク、入庫を待って覚えた指定のあるワーク）、仮の ID のワークか。
    /// 入庫しているワークには、その場で当てる（形と入庫のもとの確かめは、ワークの記録がする）。まだ入庫していない ID なら、覚える。
    /// </summary>
    public static HostDesignationDecision Decide(HostDesignationRequest request, HostDesignationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(facts);
        if (facts.Previous is { } previous)
        {
            return previous.Request == request
                ? new HostDesignationDecision.Replay(previous.Answer, $"コマンド {request.Command} の指定は、もう受けています。前の答えを返します（2度は当てません）。")
                : new HostDesignationDecision.Refuse(HostDesignationRefusal.CommandIdReused, $"コマンド {request.Command} は、中身の違う指定で、もう使われています。");
        }

        if (facts.Source != DesignationSource.Upstream)
        {
            return new HostDesignationDecision.Refuse(HostDesignationRefusal.DesignatedOnScreen, "この現場では、入庫の指定を画面でします（入庫の指定をするもとが「画面」）。");
        }

        if (!facts.Recipes.Contains(request.Recipe))
        {
            return new HostDesignationDecision.Refuse(HostDesignationRefusal.RecipeNotFound, $"レシピ {request.Recipe.Value} は、登録にありません。");
        }

        if (!facts.Sizes.Contains(request.Size))
        {
            return new HostDesignationDecision.Refuse(HostDesignationRefusal.SizeNotFound, $"サイズ {request.Size.Value} は、登録にありません。");
        }

        if (facts.Record is { } record)
        {
            if (record.Stage is WorkDesignated)
            {
                return new HostDesignationDecision.Refuse(HostDesignationRefusal.AlreadyDesignated, $"ワーク {request.Work} は、もう指定してあります。");
            }

            // 仮の ID のワークは、上位からは指定しない（上位は現物を見ていないので、どの現物かを決められない。
            // 人が ID を直してから指定する。画面からの指定は、人が現物を見るので当てる。2026-12-16 に決定）
            return record.Origin == WorkIdOrigin.Temporary
                ? new HostDesignationDecision.Refuse(
                    HostDesignationRefusal.TemporaryWorkId, $"ワーク {request.Work} は仮の ID なので、上位からは指定しません（人が ID を直してから指定してください）。")
                : new HostDesignationDecision.Apply($"ワーク {request.Work} は入庫しているので、その場で当てます。");
        }

        return facts.PendingForWork is { } pending
            ? new HostDesignationDecision.Refuse(
                HostDesignationRefusal.AlreadyDesignated, $"ワーク {request.Work} には、入庫を待って覚えた指定（コマンド {pending.Request.Command}）が、もうあります。")
            : new HostDesignationDecision.Remember($"ワーク {request.Work} は、まだ入庫していないので、指定を覚えます（入庫したら当てます）。");
    }

    /// <summary>ワークの記録が、上位の側からの指定を断ったわけを、通信の言葉にする。</summary>
    /// <exception cref="ArgumentOutOfRangeException">断りでない結果、上位の側からの指定では起きない結果のとき。</exception>
    public static HostDesignationRefusal RefusalOf(DesignationResult result) => result switch
    {
        DesignationResult.AlreadyDesignated => HostDesignationRefusal.AlreadyDesignated,
        DesignationResult.RecipeNotFound => HostDesignationRefusal.RecipeNotFound,
        DesignationResult.SizeNotFound => HostDesignationRefusal.SizeNotFound,
        DesignationResult.InputFormMismatch => HostDesignationRefusal.InputFormMismatch,
        DesignationResult.OutputFormMismatch => HostDesignationRefusal.OutputFormMismatch,
        DesignationResult.EntrySourceNotLoader => HostDesignationRefusal.EntrySourceNotLoader,
        DesignationResult.DesignatedOnScreen => HostDesignationRefusal.DesignatedOnScreen,
        DesignationResult.Designated or DesignationResult.WorkNotFound or DesignationResult.DesignatedByUpstream =>
            throw new ArgumentOutOfRangeException(nameof(result), result, "上位の側からの指定を、断ったわけではありません。"),
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, "知らない、指定の結果です。"),
    };

    /// <summary>
    /// 指定の取り消しを、どう扱うか。画面で指定する現場では、断る。入庫を待って覚えている指定があれば、それを捨てる。
    /// なければ、ワークの記録に取り消しを頼む（まだ運び始めていなければ、取り消せる）。
    /// </summary>
    public static HostCancelDecision DecideCancel(DesignationSource source, HostDesignation? pendingForWork)
    {
        if (source != DesignationSource.Upstream)
        {
            return new HostCancelDecision.Refuse(HostDesignationCancelResult.DesignatedOnScreen, "この現場では、入庫の指定を画面でするので、上位からは取り消しません。");
        }

        return pendingForWork is { } pending
            ? new HostCancelDecision.DropRemembered(pending, $"入庫を待って覚えた指定（コマンド {pending.Request.Command}）を、捨てます。")
            : new HostCancelDecision.Withdraw("ワークの記録に、指定の取り消しを頼みます（まだ運び始めていなければ、取り消せます）。");
    }

    /// <summary>ワークの記録の、指定の取り消しの結果を、通信の言葉にする。</summary>
    public static HostDesignationCancelResult CancelResultOf(DesignationWithdrawal result) => result switch
    {
        DesignationWithdrawal.Withdrawn => HostDesignationCancelResult.Canceled,
        DesignationWithdrawal.WorkNotFound or DesignationWithdrawal.NotDesignated => HostDesignationCancelResult.NotDesignated,
        DesignationWithdrawal.AlreadyMoving => HostDesignationCancelResult.AlreadyMoving,
        _ => throw new ArgumentOutOfRangeException(nameof(result), result, "知らない、指定の取り消しの結果です。"),
    };
}

/// <summary>運転を停止にしたのは、だれか。</summary>
internal enum HostStopper
{
    /// <summary>上位。</summary>
    Host,

    /// <summary>人（画面）。</summary>
    Person,
}

/// <summary>上位からの運転のスタートの判断。</summary>
internal abstract record HostStartDecision(string Why)
{
    /// <summary>スタートにする（画面のスタートと同じ確かめは、このあと通る）。</summary>
    public sealed record Accept(string Why) : HostStartDecision(Why);

    /// <summary>断る。</summary>
    public sealed record Refuse(HostStartResult Result, string Why) : HostStartDecision(Why);
}

/// <summary>運転のスタートと停止の判断（だれが止めたか）。</summary>
internal static class HostOperationRules
{
    /// <summary>上位からのスタートを、受けるか。人が画面で止めたもの（起動のときの停止も）は、断る。</summary>
    public static HostStartDecision DecideHostStart(HostOperationHold hold) => hold switch
    {
        HostOperationHold.StoppedByPerson => new HostStartDecision.Refuse(
            HostStartResult.StoppedByPerson, "人が画面で止めた（起動のときの停止も）ので、上位からはスタートしません。画面からスタートしてください。"),
        HostOperationHold.StoppedByHost => new HostStartDecision.Accept("上位が止めたものなので、上位からスタートします。"),
        HostOperationHold.Running => new HostStartDecision.Accept("もうスタートしています。"),
        _ => throw new ArgumentOutOfRangeException(nameof(hold), hold, "決めていない値の、運転状態です。"),
    };

    /// <summary>
    /// 停止にしたあとの、だれが止めたか。人が止めたら、いつも「人が止めた」（上位が止めたあとでも）。
    /// 上位が止めたら、スタートしていたときだけ「上位が止めた」（人が止めたものは、人が止めたまま）。
    /// </summary>
    public static HostOperationHold AfterStop(HostOperationHold before, HostStopper by) => (before, by) switch
    {
        (HostOperationHold.Running or HostOperationHold.StoppedByHost or HostOperationHold.StoppedByPerson, HostStopper.Person) => HostOperationHold.StoppedByPerson,
        (HostOperationHold.Running or HostOperationHold.StoppedByHost, HostStopper.Host) => HostOperationHold.StoppedByHost,
        (HostOperationHold.StoppedByPerson, HostStopper.Host) => HostOperationHold.StoppedByPerson,
        _ => throw new ArgumentOutOfRangeException(nameof(before), (before, by), "決めていない値の、運転状態か、止めた者です。"),
    };

    /// <summary>
    /// 今の運転状態と、だれが止めたか。動いていれば「スタート」。止まっていれば、最後に止めた者（覚えていなければ、安全側で、人）。
    /// </summary>
    /// <param name="running">運転状態がスタートか（配車が持つ）。</param>
    /// <param name="lastStop">最後に停止にしたときに覚えた、だれが止めたか。</param>
    public static HostOperationHold HoldOf(bool running, HostOperationHold lastStop) =>
        running ? HostOperationHold.Running : lastStop == HostOperationHold.StoppedByHost ? HostOperationHold.StoppedByHost : HostOperationHold.StoppedByPerson;
}

/// <summary>出来事を、セルとしての報告にする決まり。</summary>
internal static class HostCellReports
{
    /// <summary>
    /// ワークの所在（装置の上の加工の段階も）が変わったことを、報告にする。順は、搬送の様子（積んだ、降ろした）、所在の変化、
    /// 工程の進み具合（始まった、終わった）か出庫できる、警報（要確認、所在不明）。
    /// </summary>
    /// <param name="stage">変わったあとの、ワークの進み具合（終わった工程の数は、「加工が終わった」で、もう進んでいる）。</param>
    public static IReadOnlyList<HostReportContent> OfMove(WorkId work, WorkLocation before, WorkLocation after, WorkStage stage) =>
        OfMove(work, before, after, RecipeOf(stage));

    /// <summary>ワークの進み具合を、指定とレシピの進み具合の形にする。</summary>
    public static HostCellRecipeProgress RecipeOf(WorkStage stage) => stage switch
    {
        WorkDesignated designated => new HostCellDesignated(designated.Recipe.Id, designated.Size, designated.Priority, designated.CompletedSteps, designated.Recipe.Steps.Count),
        AwaitingDesignation => HostCellRecipeProgress.NotDesignated,
        _ => throw new ArgumentOutOfRangeException(nameof(stage), stage, "知らない、ワークの進み具合です。"),
    };

    /// <summary><see cref="OfMove(WorkId, WorkLocation, WorkLocation, WorkStage)"/> と同じ。進み具合を、指定とレシピの進み具合の形で受ける。</summary>
    /// <param name="recipe">変わったあとの、指定とレシピの進み具合（記録から外れたワークは、まだ指定していないものとして渡す：工程は報告しない）。</param>
    public static IReadOnlyList<HostReportContent> OfMove(WorkId work, WorkLocation before, WorkLocation after, HostCellRecipeProgress recipe)
    {
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(before);
        ArgumentNullException.ThrowIfNull(after);
        ArgumentNullException.ThrowIfNull(recipe);
        List<HostReportContent> reports = [];
        if (HostEventReports.ProgressOf(before, after) is var (transport, progress))
        {
            reports.Add(new HostCellTransportReport(transport.Value, work, progress));
        }

        if (HostEventReports.LocationChange(work, before, after) is { } moved)
        {
            reports.Add(moved);
        }

        if (recipe is HostCellDesignated designated)
        {
            switch (before, after)
            {
                case (InAgv, OnDevice { Device: var device, Phase: DeviceWorkPhase.Processing }):
                    reports.Add(new HostProcessStepReport(work, designated.CompletedSteps + 1, device, HostStepState.Started));
                    break;
                case (OnDevice { Device: var at, Phase: not DeviceWorkPhase.Finished }, OnDevice { Device: var device, Phase: DeviceWorkPhase.Finished }) when at == device && designated.CompletedSteps >= 1:
                    reports.Add(new HostProcessStepReport(work, designated.CompletedSteps, device, HostStepState.Finished));
                    break;
                case (InAgv, OnLoader { Loader: var loader }) when designated.CompletedSteps >= designated.TotalSteps:
                    reports.Add(new HostWorkReadyToExitReport(work, loader));
                    break;
                default:
                    break; // 工程の進み具合ではない動き（人の手直し、加工のリクエストの出し直し、など）
            }
        }

        switch (before, after)
        {
            case (not OnDevice { Phase: DeviceWorkPhase.NeedsCheck }, OnDevice { Device: var device, Phase: DeviceWorkPhase.NeedsCheck }):
                reports.Add(new HostAlarmReport(HostAlarm.WorkNeedsCheck, $"ワーク {work} が、装置 {device} の上で要確認になりました（加工のリクエストを断られたか、返事がありませんでした）。"));
                break;
            case (not WorkLocationUnknown, WorkLocationUnknown { Reason: var reason }):
                reports.Add(new HostAlarmReport(HostAlarm.WorkLost, $"ワーク {work} が、所在不明になりました（{LostText(reason)}）。"));
                break;
            default:
                break; // 警報にする動きではない
        }

        return reports;
    }

    /// <summary>ワークの記録を、問い合わせの答えの形にする。</summary>
    public static HostCellWork WorkOf(WorkRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var recipe = RecipeOf(record.Stage);
        var state = (record.Location, recipe) switch
        {
            (WorkLocationUnknown, _) => HostCellWorkState.Lost,
            (_, HostCellNotDesignated) => HostCellWorkState.AwaitingDesignation,
            (InAgv, _) => HostCellWorkState.InTransport,
            (OnDevice { Phase: DeviceWorkPhase.Processing }, _) => HostCellWorkState.Processing,
            (OnDevice { Phase: DeviceWorkPhase.Finished }, _) => HostCellWorkState.ProcessingFinished,
            (OnDevice { Phase: DeviceWorkPhase.NeedsCheck }, _) => HostCellWorkState.NeedsCheck,
            (OnLoader, HostCellDesignated { CompletedSteps: var done, TotalSteps: var total }) => done >= total ? HostCellWorkState.ReadyToExit : HostCellWorkState.WaitingForTransport,
            var unknown => throw new ArgumentOutOfRangeException(nameof(record), unknown, "知らない、ワークの所在です。"),
        };
        return new HostCellWork(record.Id, HostWorkPlace.Of(record.Location), state, recipe);
    }

    private static string LostText(WorkLostReason reason) => reason switch
    {
        WorkLostReason.IdMismatch => "受け渡しの完了で届いたワークの ID が、約束と違いました",
        WorkLostReason.TransferInterrupted => "受け渡しの途中で、搬送を取りやめました",
        WorkLostReason.RestartedOnAgv => "AGV の中にあったまま、再起動しました",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、所在不明になったわけです。"),
    };
}
