using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>
/// 上位からの搬送の頼みを、受けるか断るかの判断（docs/domain/host-link.md「上位からの搬送の頼み」）。副作用のない計算なので、表で確かめる。
/// 現場：ローダー LD0001（そのままで入庫、フレームで出庫）、装置 FR0001（そのまま → フレーム）、DC0001（フレーム → フレーム）、
/// BR0001（そのまま → そのまま。受け渡しパネルが登録にない）、XX0001（登録にあるが、ワークの設定がない）。
/// </summary>
public class HostTransportRulesTests
{
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly LoaderSerialNumber Ld9 = new("LD0009"); // 登録にない
    private static readonly DeviceSerialNumber Fr1 = new("FR0001");
    private static readonly DeviceSerialNumber Dc1 = new("DC0001");
    private static readonly DeviceSerialNumber Br1 = new("BR0001");
    private static readonly DeviceSerialNumber Xx1 = new("XX0001");
    private static readonly WorkId W1 = new("W-1");
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 9, 0, 0, TimeSpan.Zero);
    private static readonly CarrierTypeId BareCarrier = new("bare-carrier");
    private static readonly CarrierTypeId FrameCarrier = new("frame-carrier");

    private static WorkAcceptor Loader(LoaderSerialNumber loader) => WorkAcceptor.Loader(loader);

    private static WorkAcceptor Device(DeviceSerialNumber device) => WorkAcceptor.Device(device);

    private static HostWorkTransportRequest Request(WorkAcceptor destination) => new(C1, W1, destination);

    /// <summary>ワークの記録（進み具合は、判断に使わない。テストから作れる「指定が済んだ」にしておく）。</summary>
    private static WorkRecord Work(WorkLocation location) =>
        new(
            new WorkNumber(1),
            W1,
            WorkForm.Bare,
            location,
            WorkEntrySource.Loader(Ld1),
            Now,
            Now,
            new WorkDesignated(new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(Fr1, new DeviceDataName("d"))])]), new WorkSizeId("12インチ"), WorkPriority.None, 0));

    /// <summary>いつもの現場の事実（ワークは、渡した記録。キャリアの種類は、どちらの形も決めてある。運転はスタート）。</summary>
    private static HostTransportFacts Facts(WorkRecord? work, bool carriers = true) => new(
        Remembered: null,
        Work: work,
        WorkInTransport: false,
        Devices: new Dictionary<DeviceSerialNumber, DeviceWorkSetting>
        {
            [Fr1] = new(Fr1, WorkForm.Bare, WorkForm.Framed, 1),
            [Dc1] = new(Dc1, WorkForm.Framed, WorkForm.Framed, 1),
            [Br1] = new(Br1, WorkForm.Bare, WorkForm.Bare, 1),
        },
        Loaders: new Dictionary<LoaderSerialNumber, LoaderWorkSetting> { [Ld1] = new(WorkForm.Bare, WorkForm.Framed, 2) },
        CarrierFor: form => !carriers ? WorkCarrier.NotSet : WorkCarrier.Of(form == WorkForm.Bare ? BareCarrier : FrameCarrier),
        PlaceOf: place => place switch
        {
            LoaderAcceptor { SerialNumber: var l } when l == Ld1 => new HostTransferPlace(new PanelId("L1"), "loader:LD0001"),
            DeviceAcceptor { SerialNumber: var d } when d == Fr1 => new HostTransferPlace(new PanelId("P1"), "device:FR0001"),
            DeviceAcceptor { SerialNumber: var d } when d == Dc1 => new HostTransferPlace(new PanelId("P2"), "device:DC0001"),
            DeviceAcceptor { SerialNumber: var d } when d == Xx1 => new HostTransferPlace(new PanelId("P9"), "device:XX0001"),
            _ => null,
        },
        Running: true,
        Now: Now);

    private static HostRequestRefusal RefusalOf(HostTransportDecision decision) => Assert.IsType<HostTransportDecision.Refuse>(decision).Reason;

    private static HostTransportPlan PlanOf(HostTransportDecision decision) => Assert.IsType<HostTransportDecision.Carry>(decision).Plan;

    [Fact]
    public void 所在から搬送元を決めローダーの入庫する形と装置の受け取る形が合えば受ける()
    {
        var plan = PlanOf(HostTransportRules.Decide(Request(Device(Fr1)), Facts(Work(new OnLoader(Ld1)))));

        Assert.Equal(
            new HostTransportPlan(
                RegisterAtSource: false,
                Source: Loader(Ld1),
                From: new HostTransferPlace(new PanelId("L1"), "loader:LD0001"),
                To: new HostTransferPlace(new PanelId("P1"), "device:FR0001"),
                Form: WorkForm.Bare,
                Carrier: BareCarrier,
                Priority: TransportPriority.Unranked,
                NeededBy: Now,
                Waiting: HostWaitingReason.NotWaiting),
            plan);
    }

    [Fact]
    public void 装置から運ぶときの形は搬送元の装置の出す形でキャリアの種類もその形で決まる()
    {
        // 記録の形（そのまま）ではなく、搬送元 FR0001 の出す形（フレーム）で確かめる
        var toDevice = PlanOf(HostTransportRules.Decide(Request(Device(Dc1)), Facts(Work(new OnDevice(Fr1, DeviceWorkPhase.Processing)))));
        var toLoader = PlanOf(HostTransportRules.Decide(Request(Loader(Ld1)), Facts(Work(new OnDevice(Dc1, DeviceWorkPhase.Finished)))));

        Assert.Equal((Device(Fr1), WorkForm.Framed, FrameCarrier), (toDevice.Source, toDevice.Form, toDevice.Carrier));
        Assert.Equal((Device(Dc1), WorkForm.Framed, FrameCarrier), (toLoader.Source, toLoader.Form, toLoader.Carrier)); // ローダーは、出庫する形で受け取る
    }

    [Fact]
    public void 優先度と必要時刻は添えた値を使い省いたら順位なしと頼みを受けた時刻()
    {
        var needed = Now.AddMinutes(30);
        var given = Request(Device(Fr1)) with { Priority = WorkPriority.Rank(3), NeededBy = HostNeededBy.At(needed) };

        var plan = PlanOf(HostTransportRules.Decide(given, Facts(Work(new OnLoader(Ld1)))));
        var omitted = PlanOf(HostTransportRules.Decide(Request(Device(Fr1)), Facts(Work(new OnLoader(Ld1)))));

        Assert.Equal((TransportPriority.Rank(3), needed), (plan.Priority, plan.NeededBy));
        Assert.Equal((TransportPriority.Unranked, Now), (omitted.Priority, omitted.NeededBy));
    }

    [Fact]
    public void 運転が停止のあいだも受けて待っていると答える()
    {
        var plan = PlanOf(HostTransportRules.Decide(Request(Device(Fr1)), Facts(Work(new OnLoader(Ld1))) with { Running = false }));

        Assert.Equal(HostWaitingReason.OperationStopped, plan.Waiting);
    }

    [Fact]
    public void 添えた搬送元が所在と合えば受け合わなければ断る()
    {
        var facts = Facts(Work(new OnLoader(Ld1)));

        Assert.IsType<HostTransportDecision.Carry>(HostTransportRules.Decide(Request(Device(Fr1)) with { Source = HostRequestedSource.At(Loader(Ld1)) }, facts));
        Assert.Equal(HostRequestRefusal.SourceMismatch, RefusalOf(HostTransportRules.Decide(Request(Device(Fr1)) with { Source = HostRequestedSource.At(Device(Dc1)) }, facts)));
    }

    [Fact]
    public void 知らないIDは搬送元のローダーを添えた頼みならそこにある記録を作って運ぶ()
    {
        var plan = PlanOf(HostTransportRules.Decide(Request(Device(Fr1)) with { Source = HostRequestedSource.At(Loader(Ld1)) }, Facts(work: null)));

        Assert.True(plan.RegisterAtSource);
        Assert.Equal((Loader(Ld1), WorkForm.Bare), (plan.Source, plan.Form));
    }

    [Fact]
    public void 知らないIDは搬送元の装置を添えた頼みでもそこにある記録を作って装置の出す形で運ぶ()
    {
        var plan = PlanOf(HostTransportRules.Decide(Request(Device(Dc1)) with { Source = HostRequestedSource.At(Device(Fr1)) }, Facts(work: null)));

        Assert.True(plan.RegisterAtSource);
        Assert.Equal((Device(Fr1), WorkForm.Framed, FrameCarrier), (plan.Source, plan.Form, plan.Carrier));
        Assert.Equal((new PanelId("P1"), "device:FR0001"), (plan.From.Panel, plan.From.Endpoint));
    }

    public static TheoryData<string, HostRequestRefusal> UnknownWorkRefusals => new()
    {
        { "none", HostRequestRefusal.UnknownWorkWithoutSource },
        { "deviceWithoutSetting", HostRequestRefusal.SourceNotRegistered }, // ワークの設定のない装置は、出す形がわからない
        { "unregisteredLoader", HostRequestRefusal.SourceNotRegistered },
    };

    [Theory]
    [MemberData(nameof(UnknownWorkRefusals))]
    public void 知らないIDで搬送元がないか記録を作れなければ断る(string source, HostRequestRefusal expected)
    {
        var requested = source switch
        {
            "none" => HostRequestedSource.NotGiven,
            "deviceWithoutSetting" => HostRequestedSource.At(Device(Xx1)),
            _ => HostRequestedSource.At(Loader(Ld9)),
        };

        Assert.Equal(expected, RefusalOf(HostTransportRules.Decide(Request(Device(Fr1)) with { Source = requested }, Facts(work: null))));
    }

    public static TheoryData<string, HostRequestRefusal> LocationRefusals => new()
    {
        { "unknown", HostRequestRefusal.WorkNotTransportable },
        { "agv", HostRequestRefusal.WorkNotTransportable },
        { "needsCheck", HostRequestRefusal.WorkNotTransportable },
    };

    [Theory]
    [MemberData(nameof(LocationRefusals))]
    public void 所在不明と要確認とAGVの中のワークは断る(string location, HostRequestRefusal expected)
    {
        WorkLocation at = location switch
        {
            "unknown" => new WorkLocationUnknown(WorkLostReason.IdMismatch),
            "agv" => new InAgv(new TransportId(5)),
            _ => new OnDevice(Fr1, DeviceWorkPhase.NeedsCheck),
        };

        Assert.Equal(expected, RefusalOf(HostTransportRules.Decide(Request(Device(Dc1)), Facts(Work(at)))));
    }

    [Fact]
    public void 同じものを運ぶ搬送がもうあれば断る()
    {
        var facts = Facts(Work(new InAgv(new TransportId(5)))) with { WorkInTransport = true };

        Assert.Equal(HostRequestRefusal.AlreadyInTransport, RefusalOf(HostTransportRules.Decide(Request(Device(Fr1)), facts)));
    }

    public static TheoryData<string, HostRequestRefusal> DestinationRefusals => new()
    {
        { "LD0009", HostRequestRefusal.DestinationNotRegistered }, // 登録にないローダー
        { "BR0001", HostRequestRefusal.DestinationNotRegistered }, // ワークの設定はあるが、受け渡しパネルが登録にない
        { "XX0001", HostRequestRefusal.DestinationNotRegistered }, // 登録にあるが、ワークの設定がない
        { "DC0001", HostRequestRefusal.DestinationCannotAccept }, // そのままのワークを、フレームで受け取る装置へ
        { "LD0001", HostRequestRefusal.DestinationCannotAccept }, // 今いるところへ
    };

    [Theory]
    [MemberData(nameof(DestinationRefusals))]
    public void 搬送先が登録にないか受けられなければ断る(string destination, HostRequestRefusal expected)
    {
        var to = destination.StartsWith("LD", StringComparison.Ordinal) ? Loader(new LoaderSerialNumber(destination)) : Device(new DeviceSerialNumber(destination));

        Assert.Equal(expected, RefusalOf(HostTransportRules.Decide(Request(to), Facts(Work(new OnLoader(Ld1))))));
    }

    [Fact]
    public void 搬送元にワークの設定がなければ形がわからないので断る()
    {
        Assert.Equal(
            HostRequestRefusal.SourceNotRegistered,
            RefusalOf(HostTransportRules.Decide(Request(Device(Fr1)), Facts(Work(new OnDevice(Xx1, DeviceWorkPhase.Processing))))));
    }

    [Fact]
    public void その形を運ぶキャリアの種類を決めていなければ断る()
    {
        Assert.Equal(
            HostRequestRefusal.CarrierNotDecided,
            RefusalOf(HostTransportRules.Decide(Request(Device(Fr1)), Facts(Work(new OnLoader(Ld1)), carriers: false))));
    }

    [Fact]
    public void 同じコマンドIDの頼みは中身が同じなら前の答えを返し違えば断る()
    {
        var first = Request(Device(Fr1)) with { Priority = WorkPriority.Rank(2) };
        var remembered = new HostCommand(first, new WorkNumber(1), Loader(Ld1), new HostDispatch.Requested(new TransportId(7)), new HostRequestAccepted(HostWaitingReason.OperationStopped), Now)
        {
            Progress = HostTransportProgress.Completed,
            Ended = true,
        };
        // 前の頼みのあとに様子が変わっていても（ワークは AGV の中、運転はスタート）、前の答えのまま
        var facts = Facts(Work(new InAgv(new TransportId(7)))) with { Remembered = remembered };

        var same = HostTransportRules.Decide(Request(Device(Fr1)) with { Priority = WorkPriority.Rank(2) }, facts);
        var differentPriority = HostTransportRules.Decide(Request(Device(Fr1)), facts);
        var differentDestination = HostTransportRules.Decide(Request(Device(Dc1)) with { Priority = WorkPriority.Rank(2) }, facts);

        Assert.Equal(new HostRequestAccepted(HostWaitingReason.OperationStopped), Assert.IsType<HostTransportDecision.Replay>(same).Answer);
        Assert.Equal(HostRequestRefusal.CommandIdReused, RefusalOf(differentPriority));
        Assert.Equal(HostRequestRefusal.CommandIdReused, RefusalOf(differentDestination));
    }

    public static TheoryData<HostTransportProgress, bool> ProgressSteps => new()
    {
        { HostTransportProgress.AgvAssigned, false },
        { HostTransportProgress.Loaded, false },
        { HostTransportProgress.Unloaded, false },
        { HostTransportProgress.Interrupted, false }, // 中断した搬送は、画面でやり直せるので、まだ終わっていない
        { HostTransportProgress.Completed, true },
        { HostTransportProgress.Canceled, true },
    };

    [Theory]
    [MemberData(nameof(ProgressSteps))]
    public void 進み具合を進め終わったと取りやめたで終わりにする(HostTransportProgress progress, bool ended)
    {
        var command = new HostCommand(Request(Device(Fr1)), new WorkNumber(1), Loader(Ld1), new HostDispatch.Requested(new TransportId(7)), new HostRequestAccepted(HostWaitingReason.NotWaiting), Now);

        var advanced = command.Advance(progress, HostWaitingReason.NotWaiting, Now);

        Assert.Equal((progress, ended), (advanced.Progress, advanced.Ended));
    }

    [Fact]
    public void 終わった頼みの進み具合は変えず同じ進み具合も変えない()
    {
        var command = new HostCommand(Request(Device(Fr1)), new WorkNumber(1), Loader(Ld1), new HostDispatch.Requested(new TransportId(7)), new HostRequestAccepted(HostWaitingReason.NotWaiting), Now);
        var completed = command.Advance(HostTransportProgress.Completed, HostWaitingReason.NotWaiting, Now);
        var waiting = command.Advance(HostTransportProgress.Waiting, HostWaitingReason.NoRoute, Now);

        Assert.Same(completed, completed.Advance(HostTransportProgress.Canceled, HostWaitingReason.NotWaiting, Now)); // 遅れて届いた取りやめ
        Assert.Same(waiting, waiting.Advance(HostTransportProgress.Waiting, HostWaitingReason.NoRoute, Now)); // 同じ知らせが重なった
        Assert.NotSame(waiting, waiting.Advance(HostTransportProgress.Waiting, HostWaitingReason.NoAgvForCarrier, Now)); // わけが変わった
    }

    [Theory]
    [InlineData(HostTransportProgress.Accepted, true)]
    [InlineData(HostTransportProgress.Waiting, true)] // 運べる AGV がいなくて待っていたあと、割り当てた
    [InlineData(HostTransportProgress.AgvAssigned, false)] // 付け替えのあとに割り当て直しても、同じ進み具合
    [InlineData(HostTransportProgress.Loaded, false)] // 遅れて届いた知らせで、進み具合を戻さない
    [InlineData(HostTransportProgress.Unloaded, false)]
    [InlineData(HostTransportProgress.Interrupted, false)]
    [InlineData(HostTransportProgress.Completed, false)]
    [InlineData(HostTransportProgress.Canceled, false)]
    public void AGVを割り当てたはまだ積んでいない頼みだけを進める(HostTransportProgress from, bool advances)
    {
        var accepted = new HostCommand(Request(Device(Fr1)), new WorkNumber(1), Loader(Ld1), new HostDispatch.Requested(new TransportId(7)), new HostRequestAccepted(HostWaitingReason.NotWaiting), Now);
        var command = from == HostTransportProgress.Accepted
            ? accepted
            : accepted.Advance(from, from == HostTransportProgress.Waiting ? HostWaitingReason.NoRoute : HostWaitingReason.NotWaiting, Now);

        var assigned = command.AssignAgv(Now);

        if (advances)
        {
            Assert.Equal((HostTransportProgress.AgvAssigned, HostWaitingReason.NotWaiting, false), (assigned.Progress, assigned.Waiting, assigned.Ended));
        }
        else
        {
            Assert.Same(command, assigned);
        }
    }
}
