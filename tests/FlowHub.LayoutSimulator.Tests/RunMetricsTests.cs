using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>構成を比べるシミュレーションの数字の数え方（tools/FlowHub.LayoutSimulator/README.md「数字の数え方」）のテスト。</summary>
public sealed class RunMetricsTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly TransportId T1 = new(1);
    private static readonly TransportId T2 = new(2);

    private static DateTimeOffset At(double minutes) => Start + TimeSpan.FromMinutes(minutes);

    private static TransportObservation Transport(TransportId id, double neededByMinutes, TransportPhase phase = TransportPhase.Underway) =>
        new(id, At(neededByMinutes), phase);

    private static Observation Seen(params TransportObservation[] transports) => new(transports, [], []);

    private static Observation Seen(AgvObservation agv) => new([], [agv], []);

    // ---- ワーク ----

    private static WorkObservation Work(string id, double enteredMinutes, WorkSpot spot, string? device = null) => new(id, At(enteredMinutes), spot, device);

    private static Observation Works(params WorkObservation[] works) => new([], [], []) { Works = works };

    [Fact]
    public void 搬送の数字を消耗品とワークに分ける()
    {
        var metrics = new RunMetrics(Start);
        metrics.Observe(At(1), Seen(Transport(T1, 1), Transport(T2, 0) with { Kind = TransportKind.Work }));
        metrics.Observe(At(4), Seen(Transport(T1, 1, TransportPhase.Unloaded), Transport(T2, 0, TransportPhase.Unloaded) with { Kind = TransportKind.Work }));

        var report = metrics.Finish(At(60));

        Assert.Equal(2, report.Delivered);
        Assert.Equal(new TransportStats(1, TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(3)), report.ByKind[TransportKind.Consumable]);
        Assert.Equal(new TransportStats(1, TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(4)), report.ByKind[TransportKind.Work]);
    }

    [Fact]
    public void 入庫から出庫までの時間は数える時間に出庫したワークだけを数える()
    {
        var metrics = new RunMetrics(At(30));
        metrics.Observe(At(20), Works(Work("W-1", 0, WorkSpot.Shipped))); // ならしの時間に出庫：数えない
        metrics.Observe(At(40), Works(Work("W-1", 0, WorkSpot.Shipped), Work("W-2", 10, WorkSpot.Shipped))); // 入庫はならしの時間でも数える
        metrics.Observe(At(50), Works(Work("W-2", 10, WorkSpot.Shipped), Work("W-3", 35, WorkSpot.Shipped)));
        metrics.Observe(At(55), Works()); // 取り出された

        var report = metrics.Finish(At(90));

        Assert.Equal(2, report.WorksShipped);
        Assert.Equal(TimeSpan.FromMinutes(22.5), report.AverageLeadTime); // 30分と15分
        Assert.Equal(TimeSpan.FromMinutes(30), report.LongestLeadTime);
        Assert.Equal(2, report.WorksShippedPerHour);
    }

    [Fact]
    public void 加工を終えてから運び出されるまでの時間を数える()
    {
        var metrics = new RunMetrics(Start);
        metrics.Observe(At(1), Works(Work("W-1", 0, WorkSpot.FinishedOnDevice, "AA0001")));
        metrics.Observe(At(3), Works(Work("W-1", 0, WorkSpot.FinishedOnDevice, "AA0001"), Work("W-2", 0, WorkSpot.FinishedOnDevice, "BB0001")));
        metrics.Observe(At(5), Works(Work("W-1", 0, WorkSpot.Other), Work("W-2", 0, WorkSpot.FinishedOnDevice, "BB0001")));
        metrics.Observe(At(9), Works(Work("W-2", 0, WorkSpot.Other)));

        var report = metrics.Finish(At(60));

        Assert.Equal(2, report.FinishedWaits);
        Assert.Equal(TimeSpan.FromMinutes(5), report.AverageFinishedWait);
        Assert.Equal(TimeSpan.FromMinutes(6), report.LongestFinishedWait);
    }

    [Fact]
    public void 装置がワークを待った時間を装置ごとに数える()
    {
        var metrics = new RunMetrics(At(10));
        metrics.Observe(At(0), new Observation([], [], []) { IdleWorkDevices = ["AA0001", "BB0001"] });
        metrics.Observe(At(20), new Observation([], [], []) { IdleWorkDevices = ["BB0001"] });

        var report = metrics.Finish(At(30));

        Assert.Equal(TimeSpan.FromMinutes(10), report.WorkDeviceIdle["AA0001"]); // ならしの時間のぶんは数えない
        Assert.Equal(TimeSpan.FromMinutes(20), report.WorkDeviceIdle["BB0001"]);
    }

    // ---- 搬送 ----

    [Fact]
    public void 必要時刻から降ろし終えるまでの時間を数える()
    {
        var metrics = new RunMetrics(measureFrom: Start);
        metrics.Observe(At(2), Seen(Transport(T1, 1)));
        metrics.Observe(At(4), Seen(Transport(T1, 1, TransportPhase.Unloaded)));
        metrics.Observe(At(6), Seen(Transport(T2, 5)));
        metrics.Observe(At(10), Seen(Transport(T2, 5, TransportPhase.Unloaded)));

        var report = metrics.Finish(At(60));

        Assert.Equal(2, report.Delivered);
        Assert.Equal(2, report.DeliveredPerHour);
        Assert.Equal(TimeSpan.FromMinutes(4), report.AverageWait);
        Assert.Equal(TimeSpan.FromMinutes(5), report.LongestWait);
    }

    [Fact]
    public void 降ろし終えたあとの完了や取りやめでは数え直さない()
    {
        var metrics = new RunMetrics(Start);
        metrics.Observe(At(1), Seen(Transport(T1, 1)));
        metrics.Observe(At(4), Seen(Transport(T1, 1, TransportPhase.Unloaded)));
        metrics.Completed(T1, At(5));
        metrics.Canceled(T1, At(5));
        metrics.Observe(At(6), Seen());

        var report = metrics.Finish(At(60));

        Assert.Equal(1, report.Delivered);
        Assert.Equal(TimeSpan.FromMinutes(3), report.LongestWait);
        Assert.Equal(0, report.Canceled);
        Assert.Equal(0, report.Reissued);
    }

    [Fact]
    public void 降ろし終えを見ないまま完了したら完了の時刻を届いた時刻にする()
    {
        var metrics = new RunMetrics(Start);
        metrics.Observe(At(1), Seen(Transport(T1, 1)));
        metrics.Completed(T1, At(6));

        Assert.Equal(TimeSpan.FromMinutes(5), metrics.Finish(At(60)).LongestWait);
    }

    [Fact]
    public void 必要時刻がならしの時間でも数える時間に届けば数え届いたのがならしの時間なら数えない()
    {
        var metrics = new RunMetrics(measureFrom: At(30));
        metrics.Observe(At(10), Seen(Transport(T1, 10), Transport(T2, 10)));
        metrics.Observe(At(25), Seen(Transport(T1, 10, TransportPhase.Unloaded), Transport(T2, 10)));
        metrics.Observe(At(40), Seen(Transport(T2, 10, TransportPhase.Unloaded)));

        var report = metrics.Finish(At(90));

        Assert.Equal(1, report.Delivered);
        Assert.Equal(TimeSpan.FromMinutes(30), report.LongestWait);
        Assert.Equal(1, report.DeliveredPerHour);
    }

    [Fact]
    public void 割り当て前に出し直した搬送は取りやめに入れず必要時刻から測り続ける()
    {
        // 搬送計画は、やり直しの判断のたびに、割り当て前の要求を取りやめて出し直す（番号は変わり、必要時刻は変わらない）
        var metrics = new RunMetrics(Start);
        metrics.Observe(At(1), Seen(Transport(T1, 1)));
        metrics.Observe(At(3), Seen(Transport(T2, 1)));
        metrics.Observe(At(9), Seen(Transport(T2, 1, TransportPhase.Unloaded)));

        var report = metrics.Finish(At(60));

        Assert.Equal(1, report.Delivered);
        Assert.Equal(TimeSpan.FromMinutes(8), report.LongestWait);
        Assert.Equal(0, report.Canceled);
        Assert.Equal(1, report.Reissued);
    }

    [Fact]
    public void 取りやめと中断と残った搬送は待ち時間に入れず別に数える()
    {
        var metrics = new RunMetrics(Start);
        var t3 = new TransportId(3);
        metrics.Observe(At(1), Seen(Transport(T1, 1), Transport(T2, 1), Transport(t3, 1)));
        metrics.Canceled(T1, At(2));
        metrics.Observe(At(3), Seen(Transport(T2, 1, TransportPhase.Interrupted), Transport(t3, 1)));

        var report = metrics.Finish(At(60));

        Assert.Equal(0, report.Delivered);
        Assert.Equal(TimeSpan.Zero, report.AverageWait);
        Assert.Equal(1, report.Canceled);
        Assert.Equal(0, report.Reissued);
        Assert.Equal(1, report.Interrupted);
        Assert.Equal(1, report.Remaining);
    }

    // ---- 装置 ----

    [Fact]
    public void 装置が止まった時間は数える時間の中だけを装置ごとに足す()
    {
        var metrics = new RunMetrics(measureFrom: At(10));
        metrics.Observe(At(5), new Observation([], [], ["AA0001"]));
        metrics.Observe(At(20), new Observation([], [], ["AA0001", "BB0001"]));
        metrics.Observe(At(25), new Observation([], [], []));

        var report = metrics.Finish(At(60));

        Assert.Equal(TimeSpan.FromMinutes(15), report.DeviceStopped["AA0001"]);
        Assert.Equal(TimeSpan.FromMinutes(5), report.DeviceStopped["BB0001"]);
    }

    // ---- AGV ----

    [Fact]
    public void AGVの使われ方の時間を足し終わりまで続いたぶんも入れる()
    {
        var metrics = new RunMetrics(Start);
        metrics.Observe(At(0), Seen(new AgvObservation(Agv1, AgvActivity.TravelingEmpty, AgvWaiting.None)));
        metrics.Observe(At(2), Seen(new AgvObservation(Agv1, AgvActivity.Carrying, AgvWaiting.None)));

        var report = metrics.Finish(At(10));

        Assert.Equal(TimeSpan.FromMinutes(2), report.AgvTime[Agv1][AgvActivity.TravelingEmpty]);
        Assert.Equal(TimeSpan.FromMinutes(8), report.AgvTime[Agv1][AgvActivity.Carrying]);
    }

    [Fact]
    public void 予約待ちはパネルごとに回数と時間を数え計画が立たない待ちは別に数える()
    {
        var waitingP2 = new AgvObservation(Agv1, AgvActivity.WaitingForReservation, AgvWaiting.For(new AgvSerialNumber("AG0002"), new PanelId("P2")));
        var blocked = new AgvObservation(Agv1, AgvActivity.WaitingForReservation, AgvWaiting.Blocked);
        var moving = new AgvObservation(Agv1, AgvActivity.TravelingEmpty, AgvWaiting.None);
        var metrics = new RunMetrics(Start);
        metrics.Observe(At(0), Seen(waitingP2));
        metrics.Observe(At(1), Seen(waitingP2)); // 続いている（回数は増えない）
        metrics.Observe(At(2), Seen(moving));
        metrics.Observe(At(3), Seen(waitingP2));
        metrics.Observe(At(4), Seen(blocked));
        metrics.Observe(At(6), Seen(moving));
        metrics.Escaped(At(6));
        metrics.WaitCycleDetected(At(6));

        var report = metrics.Finish(At(10));

        Assert.Equal(new PanelWait(2, TimeSpan.FromMinutes(3)), report.PanelWaits[new PanelId("P2")]);
        Assert.Equal(new PanelWait(1, TimeSpan.FromMinutes(2)), report.BlockedWait);
        Assert.Equal(1, report.Escapes);
        Assert.Equal(1, report.WaitCycles);
    }

    // ---- AGV の分け方 ----

    private static AgvView View(AgvState state, AgvWaiting? waiting = null, bool carrierMoving = false) =>
        new(Agv1, AgvPosition.At(new PanelId("P1"), new Heading(0)), state, CarrierRaised: true, CumulativeDistanceMm: 0)
        {
            Waiting = waiting ?? AgvWaiting.None,
            CarrierMoving = carrierMoving,
        };

    [Fact]
    public void 止まっているわけを先に見て分ける()
    {
        var waiting = AgvWaiting.For(new AgvSerialNumber("AG0002"), new PanelId("P2"));

        // 行き先があるのに進めず止まっていれば、載せていても、充電ピンの上でも、予約待ち
        Assert.Equal(AgvActivity.WaitingForReservation, AgvActivities.Of(View(AgvState.Idle, waiting), onChargingPin: true, loaded: true));
        Assert.Equal(AgvActivity.WaitingForReservation, AgvActivities.Of(View(AgvState.Idle, AgvWaiting.Blocked), onChargingPin: false, loaded: false));
        // 走っている途中で次の区間を待っていても、止まるまでは予約待ちにしない
        Assert.Equal(AgvActivity.Carrying, AgvActivities.Of(View(AgvState.Moving, waiting), onChargingPin: false, loaded: true));
        Assert.Equal(AgvActivity.Charging, AgvActivities.Of(View(AgvState.Idle), onChargingPin: true, loaded: true));
        Assert.Equal(AgvActivity.Carrying, AgvActivities.Of(View(AgvState.Idle), onChargingPin: false, loaded: true));
        Assert.Equal(AgvActivity.TravelingEmpty, AgvActivities.Of(View(AgvState.Moving), onChargingPin: true, loaded: false));
        Assert.Equal(AgvActivity.TravelingEmpty, AgvActivities.Of(View(AgvState.Idle, carrierMoving: true), onChargingPin: false, loaded: false));
        Assert.Equal(AgvActivity.Idle, AgvActivities.Of(View(AgvState.Idle), onChargingPin: false, loaded: false));
    }

    [Fact]
    public void システムが動かせない状態は5つのどれにも入れずそのほかにする()
    {
        Assert.Equal(AgvActivity.Other, AgvActivities.Of(View(AgvState.Error), onChargingPin: false, loaded: true));
        Assert.Equal(AgvActivity.Other, AgvActivities.Of(View(AgvState.EmergencyStopped), onChargingPin: true, loaded: false));
        Assert.Equal(AgvActivity.Other, AgvActivities.Of(View(AgvState.ResettingPosition), onChargingPin: false, loaded: false));
    }
}
