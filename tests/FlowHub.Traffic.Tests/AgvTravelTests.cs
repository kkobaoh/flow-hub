using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Domain;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

public class AgvTravelTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");

    private const long NoneReceived = -1;

    private static PanelId P(string id) => new(id);

    private static MoveStep Forward(string from, string to, int heading) =>
        new(MoveDirection.Forward, from, to, 800, new Pose(to, heading));

    private static RotateStep Rotate(string at, int heading) => new(at, heading, new Pose(at, heading));

    /// <summary>
    /// A →(0度) B →(0度) C で 90度へ回転し、C →(90度) D。区間は [A→B→C, 回転] と [C→D] の2つ。
    /// </summary>
    private static IReadOnlyList<TravelSection> RouteAtoD() =>
        TravelSectionBuilder.Build(
            new Pose("A", 0),
            [Forward("A", "B", 0), Forward("B", "C", 0), Rotate("C", 90), Forward("C", "D", 90)]);

    /// <summary>
    /// 位置リセットを AGV に渡し、完了の通知まで受けて、待機中にする。位置リセットの番号は 1。
    /// </summary>
    private static (AgvTravel Travel, PanelReservations Reservations) IdleAt(Pose pose)
    {
        var reservations = new PanelReservations();
        var travel = new AgvTravel(Agv1, reservations);
        travel.ResetPosition(pose);
        travel.OnCommandRequest(NoneReceived);
        travel.OnPositionResetCompleted(1);
        return (travel, reservations);
    }

    /// <summary>
    /// A から D へ出発し、最初の動作コマンド（番号 2）を AGV に渡した状態。
    /// </summary>
    private static (AgvTravel Travel, PanelReservations Reservations) MovingAlongRouteAtoD()
    {
        var (travel, reservations) = IdleAt(new Pose("A", 0));
        travel.SetRoute(RouteAtoD());
        travel.OnCommandRequest(1);
        return (travel, reservations);
    }

    private static MotionCommand Motion(long number, TravelSection section) => new(number, section.Commands);

    /// <summary>自分の番かどうかを、テストで切り替える。聞かれたパネルを覚えておく。</summary>
    private sealed class SwitchableTurnGate : ITurnGate
    {
        public bool IsOpen { get; set; } = true;

        public List<IReadOnlyList<PanelId>> Asked { get; } = [];

        public bool IsMyTurn(AgvSerialNumber agv, IReadOnlyList<PanelId> panels)
        {
            Asked.Add(panels);
            return IsOpen;
        }
    }

    // ---- 位置リセット ----

    [Fact]
    public void 登録したばかりのAGVは位置がわからない()
    {
        var travel = new AgvTravel(Agv1, new PanelReservations());

        Assert.Equal(AgvTravelStatus.Unregistered, travel.Status);
        Assert.Null(travel.Position);
    }

    [Fact]
    public void 位置リセットでパネルを予約し位置リセットのコマンドを番号1で用意する()
    {
        var reservations = new PanelReservations();
        var travel = new AgvTravel(Agv1, reservations);

        var result = travel.ResetPosition(new Pose("A", 90));

        Assert.True(result.Succeeded);
        Assert.Equal(AgvTravelStatus.ResettingPosition, travel.Status);
        Assert.Equal(new Pose("A", 90), travel.Position);
        Assert.Equal(Agv1, reservations.OwnerOf(P("A")));
        Assert.Equal([new PositionResetCommand(1, new Pose("A", 90))], travel.OnCommandRequest(NoneReceived));
    }

    [Fact]
    public void ほかのAGVが予約しているパネルには位置リセットできない()
    {
        var reservations = new PanelReservations();
        reservations.TryReserve(Agv2, [P("A")]);
        var travel = new AgvTravel(Agv1, reservations);

        var result = travel.ResetPosition(new Pose("A", 0));

        Assert.False(result.Succeeded);
        Assert.Equal(AgvTravelStatus.Unregistered, travel.Status);
        Assert.Empty(travel.OnCommandRequest(NoneReceived));
    }

    [Fact]
    public void 位置リセットの完了の通知を受けると待機中になる()
    {
        var travel = new AgvTravel(Agv1, new PanelReservations());
        travel.ResetPosition(new Pose("A", 0));
        travel.OnCommandRequest(NoneReceived);

        var outcome = travel.OnPositionResetCompleted(1);

        Assert.Equal(NotificationOutcome.Accepted, outcome);
        Assert.Equal(AgvTravelStatus.Idle, travel.Status);
    }

    [Fact]
    public void 位置リセットの完了を待っている間は出発できない()
    {
        var travel = new AgvTravel(Agv1, new PanelReservations());
        travel.ResetPosition(new Pose("A", 0));

        Assert.Throws<InvalidOperationException>(() => travel.SetRoute(RouteAtoD()));
    }

    [Fact]
    public void 予期しない位置リセットの完了の通知は無視して警告する()
    {
        var (travel, _) = IdleAt(new Pose("A", 0));

        var outcome = travel.OnPositionResetCompleted(1);

        Assert.Equal(NotificationOutcome.IgnoredUnexpected, outcome);
        Assert.Equal(AgvTravelStatus.Idle, travel.Status);
    }

    [Fact]
    public void 位置リセットすると残りの経路を捨ててほかの予約を解放する()
    {
        var (travel, reservations) = MovingAlongRouteAtoD();
        travel.EmergencyStop(); // 動作中は位置リセットできないので、先に止める

        travel.ResetPosition(new Pose("B", 180));

        Assert.Equal(AgvTravelStatus.ResettingPosition, travel.Status);
        Assert.Equal([P("B")], reservations.ReservedBy(Agv1));
    }

    [Fact]
    public void 位置リセットするとまだ渡していない動作コマンドを取り下げる()
    {
        var (travel, _) = IdleAt(new Pose("A", 0));
        travel.SetRoute(RouteAtoD()); // 動作コマンド 2 を用意したが、まだ渡していない

        travel.ResetPosition(new Pose("A", 0));

        Assert.Equal([new PositionResetCommand(3, new Pose("A", 0))], travel.OnCommandRequest(1));
    }

    // ---- コマンドの受け渡し ----

    [Fact]
    public void 番号は1から1つずつ増やして付ける()
    {
        var (travel, _) = IdleAt(new Pose("A", 0));
        var route = RouteAtoD();

        travel.SetRoute(route);

        Assert.Equal([Motion(2, route[0])], travel.OnCommandRequest(1));
    }

    [Fact]
    public void AGVがまだ受け取っていなければもう一度渡す()
    {
        var (travel, _) = IdleAt(new Pose("A", 0));
        var route = RouteAtoD();
        travel.SetRoute(route);
        travel.OnCommandRequest(1); // 渡したが、レスポンスが失われた

        var commands = travel.OnCommandRequest(1);

        Assert.Equal([Motion(2, route[0])], commands);
    }

    [Fact]
    public void AGVが受け取っていればもう一度は渡さない()
    {
        var (travel, _) = MovingAlongRouteAtoD();

        var commands = travel.OnCommandRequest(2);

        Assert.Empty(commands);
    }

    [Fact]
    public void 受信の完了の通知はログに残すだけ()
    {
        var (travel, _) = MovingAlongRouteAtoD();

        var outcome = travel.OnMotionReceived(2);

        Assert.Equal(NotificationOutcome.Logged, outcome);
        Assert.Equal(AgvTravelStatus.Moving, travel.Status);
        Assert.Equal(2, travel.LastReceiptAcknowledged); // 画面などで見られるように覚えておく
    }

    [Fact]
    public void 再起動したAGVには走りかけの動作コマンドを渡し直さず位置リセットを待つ()
    {
        var (travel, reservations) = MovingAlongRouteAtoD();

        var commands = travel.OnCommandRequest(NoneReceived);

        Assert.Empty(commands);
        Assert.Equal(AgvTravelStatus.Error, travel.Status);
        Assert.Equal(3, reservations.ReservedBy(Agv1).Count); // 渡した区間（A、B、C）の予約は保つ
    }

    [Fact]
    public void 再起動したAGVにはまだ渡していない位置リセットだけを渡す()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.EmergencyStop(); // 番号 3
        travel.OnCommandRequest(NoneReceived); // 再起動した
        travel.ResetPosition(new Pose("B", 0)); // 番号 4

        var commands = travel.OnCommandRequest(NoneReceived);

        Assert.Equal([new PositionResetCommand(4, new Pose("B", 0))], commands);
    }

    [Fact]
    public void 前回受け取った番号がまだ渡していない番号ならその次から数え直して位置リセットを渡す()
    {
        var travel = new AgvTravel(Agv1, new PanelReservations()); // 番号の覚えを消した（DB を戻したなど）
        travel.ResetPosition(new Pose("A", 0)); // 番号 1

        var request = travel.HandleCommandRequest(57); // AGV は 57 まで受け取っている

        Assert.Equal([new PositionResetCommand(58, new Pose("A", 0))], request.Commands); // 受け取ったとみなして捨てない
        Assert.Equal(new NumbersRecounted(LastIssued: 1, LastReceived: 57), request.Recount);
        Assert.Equal(59, travel.NextNumber);
        Assert.Equal(NotificationOutcome.Accepted, travel.OnPositionResetCompleted(58));
        Assert.Equal(AgvTravelStatus.Idle, travel.Status);
    }

    [Fact]
    public void 前回受け取った番号がまだ渡していない番号なら渡していない動作コマンドも数え直した番号で渡す()
    {
        var (travel, _) = IdleAt(new Pose("A", 0));
        var route = RouteAtoD();
        travel.SetRoute(route); // 番号 2

        var request = travel.HandleCommandRequest(10);

        Assert.Equal([Motion(11, route[0])], request.Commands);
        Assert.Equal(new NumbersRecounted(LastIssued: 2, LastReceived: 10), request.Recount);
        Assert.Equal(NotificationOutcome.Accepted, travel.OnMoveCompleted(11, MoveDirection.Forward, P("B")));
        Assert.Equal(NotificationOutcome.Rejected, travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"))); // 数え直す前の番号は、送っていない番号
    }

    [Fact]
    public void 前回受け取った番号が今の番号までなら数え直さない()
    {
        var (travel, _) = MovingAlongRouteAtoD();

        var request = travel.HandleCommandRequest(2);

        Assert.Empty(request.Commands);
        Assert.Equal(NumberRecount.None, request.Recount);
        Assert.Equal(3, travel.NextNumber);
    }

    [Fact]
    public void 位置を取得するリクエストには最後に把握していた位置を返す()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));

        Assert.Equal(new Pose("B", 0), travel.OnPositionRequest());
    }

    // ---- 出発と走行 ----

    [Fact]
    public void 出発するときは最初の区間のパネルだけを予約し最初の区間の動作コマンドを用意する()
    {
        var (travel, reservations) = IdleAt(new Pose("A", 0));
        var route = RouteAtoD();

        travel.SetRoute(route);

        Assert.Equal(AgvTravelStatus.Moving, travel.Status);
        Assert.Equal(["A", "B", "C"], reservations.ReservedBy(Agv1).Select(p => p.Value).Order(StringComparer.Ordinal));
        Assert.Equal([Motion(2, route[0])], travel.OnCommandRequest(1));
    }

    [Fact]
    public void 先の区間のパネルをほかのAGVが予約していても最初の区間は渡す()
    {
        var (travel, reservations) = IdleAt(new Pose("A", 0));
        reservations.TryReserve(Agv2, [P("D")]);
        var route = RouteAtoD();

        travel.SetRoute(route);

        Assert.Equal([Motion(2, route[0])], travel.OnCommandRequest(1));
    }

    [Fact]
    public void 区間のパネルをほかのAGVが予約していたら空くまでその区間を渡さない()
    {
        var (travel, reservations) = IdleAt(new Pose("A", 0));
        reservations.TryReserve(Agv2, [P("B")]);
        var route = RouteAtoD();

        travel.SetRoute(route);
        var whileReserved = travel.OnCommandRequest(1);
        reservations.Release(Agv2, P("B"));
        var dispatched = travel.TryDispatchNext();

        Assert.Empty(whileReserved);
        Assert.Equal(AgvTravelStatus.Moving, travel.Status); // 走る経路はある（順番待ち）
        Assert.True(dispatched);
        Assert.Equal([Motion(2, route[0])], travel.OnCommandRequest(1));
    }

    [Fact]
    public void 次の区間はその区間のパネルを予約できたときに渡す()
    {
        var (travel, reservations) = MovingAlongRouteAtoD();
        var route = RouteAtoD();
        reservations.TryReserve(Agv2, [P("D")]);
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"));
        travel.OnRotationCompleted(2, 90);

        var whileReserved = travel.OnCommandRequest(2);
        reservations.Release(Agv2, P("D"));
        travel.TryDispatchNext();

        Assert.Empty(whileReserved);
        Assert.Equal([Motion(3, route[1])], travel.OnCommandRequest(2));
    }

    [Fact]
    public void 自分の番でなければ区間を渡さず番が来たら渡す()
    {
        var gate = new SwitchableTurnGate { IsOpen = false };
        var reservations = new PanelReservations();
        var travel = new AgvTravel(Agv1, reservations, turnGate: gate);
        travel.ResetPosition(new Pose("A", 0));
        travel.OnCommandRequest(NoneReceived);
        travel.OnPositionResetCompleted(1);
        var route = RouteAtoD();

        travel.SetRoute(route);
        var notMyTurn = travel.OnCommandRequest(1);
        gate.IsOpen = true;
        travel.TryDispatchNext();

        Assert.Empty(notMyTurn);
        Assert.Equal([Motion(2, route[0])], travel.OnCommandRequest(1));
        Assert.Equal([P("A"), P("B"), P("C")], gate.Asked[0]);
    }

    [Fact]
    public void まだ渡していない区間でもう一度通るパネルは通り過ぎたら手放し渡すときに予約し直す()
    {
        // A→B→C と進んで C で 180度へ回転し、C→B と戻る。区間は [A→B→C, 回転] と [C→B] の2つ
        var gate = new SwitchableTurnGate();
        var reservations = new PanelReservations();
        var travel = new AgvTravel(Agv1, reservations, turnGate: gate);
        travel.ResetPosition(new Pose("A", 0));
        travel.OnCommandRequest(NoneReceived);
        travel.OnPositionResetCompleted(1);
        travel.SetRoute(TravelSectionBuilder.Build(
            new Pose("A", 0),
            [Forward("A", "B", 0), Forward("B", "C", 0), Rotate("C", 180), Forward("C", "B", 180)]));
        travel.OnCommandRequest(1);
        gate.IsOpen = false; // 次の区間は、まだ渡さない（ほかの AGV が先に通る番）

        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"));
        travel.OnRotationCompleted(2, 180);
        var whileWaiting = reservations.ReservedBy(Agv1).ToArray();
        gate.IsOpen = true;
        travel.TryDispatchNext();

        Assert.Equal([P("C")], whileWaiting); // B は、戻りの区間を渡すまで、ほかの AGV が通れる
        Assert.Equal([P("B"), P("C")], reservations.ReservedBy(Agv1).OrderBy(p => p.Value, StringComparer.Ordinal));
    }

    [Fact]
    public void 走っている間でもまだ渡していない区間は入れ替えられる()
    {
        // A→B→C で 90度へ回転する区間を走っている。残りを C→D から、C で 180度へ回転して B へ戻る経路に入れ替える
        var (travel, _) = MovingAlongRouteAtoD();
        var replaced = TravelSectionBuilder.Build(new Pose("C", 90), [Rotate("C", 180), Forward("C", "B", 180)]);

        travel.SetRoute(replaced);
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"));
        travel.OnRotationCompleted(2, 90);

        Assert.Equal([Motion(3, replaced[0])], travel.OnCommandRequest(2));
    }

    [Fact]
    public void 入れ替える経路は渡した区間を終えた姿勢から始まる()
    {
        var (travel, _) = MovingAlongRouteAtoD();

        Assert.Throws<ArgumentException>(() =>
            travel.SetRoute(TravelSectionBuilder.Build(new Pose("A", 0), [Forward("A", "B", 0)])));
        Assert.Equal(new Pose("C", 90), travel.PlanningStart);
        Assert.Equal(3, travel.CommittedCommands.Count);
    }

    [Fact]
    public void 位置リセットを待っている間は経路を決められない()
    {
        var travel = new AgvTravel(Agv1, new PanelReservations());
        travel.ResetPosition(new Pose("A", 0));

        Assert.Throws<InvalidOperationException>(() => travel.SetRoute(RouteAtoD()));
    }

    [Fact]
    public void 今いるパネルから始まらない経路では出発できない()
    {
        var (travel, _) = IdleAt(new Pose("B", 0));

        Assert.Throws<ArgumentException>(() => travel.SetRoute(RouteAtoD()));
    }

    [Fact]
    public void 前進の完了で位置を更新し後ろのパネルを解放する()
    {
        var (travel, reservations) = MovingAlongRouteAtoD();

        var outcome = travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));

        Assert.Equal(NotificationOutcome.Accepted, outcome);
        Assert.Equal(new Pose("B", 0), travel.Position);
        Assert.Null(reservations.OwnerOf(P("A")));
    }

    [Fact]
    public void あとでまた通るパネルは解放しない()
    {
        // A → B → A → C（A をあとでまた通る）
        var (travel, reservations) = IdleAt(new Pose("A", 0));
        travel.SetRoute(TravelSectionBuilder.Build(
            new Pose("A", 0),
            [
                Forward("A", "B", 0),
                new MoveStep(MoveDirection.Backward, "B", "A", 800, new Pose("A", 0)),
                new MoveStep(MoveDirection.Backward, "A", "C", 800, new Pose("C", 0)),
            ]));
        travel.OnCommandRequest(1);

        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));

        Assert.Equal(Agv1, reservations.OwnerOf(P("A")));
    }

    [Fact]
    public void 回転の完了では角度を照合せず向きは指示した角度にする()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"));

        var outcome = travel.OnRotationCompleted(2, reportedHeading: 88);

        Assert.Equal(NotificationOutcome.Accepted, outcome);
        Assert.Equal(new Pose("C", 90), travel.Position);
    }

    [Fact]
    public void 区間の最後の動作を終えたら次の区間の動作コマンドを用意する()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        var route = RouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"));

        travel.OnRotationCompleted(2, reportedHeading: 90);

        Assert.Equal([Motion(3, route[1])], travel.OnCommandRequest(2));
    }

    [Fact]
    public void 区間の途中では次の区間を用意しない()
    {
        var (travel, _) = MovingAlongRouteAtoD();

        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));

        Assert.Empty(travel.OnCommandRequest(2));
    }

    [Fact]
    public void 経路を走り終えたら待機中になり今いるパネルだけを予約している()
    {
        var (travel, reservations) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"));
        travel.OnRotationCompleted(2, reportedHeading: 90);
        travel.OnCommandRequest(2);

        var outcome = travel.OnMoveCompleted(3, MoveDirection.Forward, P("D"));

        Assert.Equal(NotificationOutcome.Accepted, outcome);
        Assert.Equal(AgvTravelStatus.Idle, travel.Status);
        Assert.Equal([P("D")], reservations.ReservedBy(Agv1));
    }

    // ---- 予期しない通知 ----

    [Fact]
    public void 直前に受け付けた通知と同じ通知は重複として無視する()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));

        var outcome = travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));

        Assert.Equal(NotificationOutcome.IgnoredDuplicate, outcome);
        Assert.Equal(new Pose("B", 0), travel.Position);
        Assert.Equal(AgvTravelStatus.Moving, travel.Status);
    }

    [Fact]
    public void 走り終えた動作コマンドの完了の通知は遅れて届いた重複として無視する()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"));
        travel.OnRotationCompleted(2, reportedHeading: 90);
        travel.OnCommandRequest(2);

        var outcome = travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));

        Assert.Equal(NotificationOutcome.IgnoredDuplicate, outcome);
        Assert.Equal(AgvTravelStatus.Moving, travel.Status);
    }

    [Fact]
    public void 位置リセットで捨てた動作コマンドの通知は古い通知として無視する()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.EmergencyStop(); // 番号 3。動作中は位置リセットできないので、先に止める
        travel.ResetPosition(new Pose("A", 0)); // 番号 4
        travel.OnCommandRequest(2);
        travel.OnPositionResetCompleted(4);

        var outcome = travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));

        Assert.Equal(NotificationOutcome.IgnoredStale, outcome);
        Assert.Equal(new Pose("A", 0), travel.Position);
        Assert.Equal(AgvTravelStatus.Idle, travel.Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(99)]
    public void 送っていない番号の通知は受け付けない(long number)
    {
        var (travel, _) = MovingAlongRouteAtoD();

        var outcome = travel.OnMoveCompleted(number, MoveDirection.Forward, P("B"));

        Assert.Equal(NotificationOutcome.Rejected, outcome);
        Assert.Equal(AgvTravelStatus.Moving, travel.Status);
    }

    [Fact]
    public void 動作コマンドでない番号の完了の通知は受け付けない()
    {
        var (travel, _) = MovingAlongRouteAtoD();

        var outcome = travel.OnMoveCompleted(1, MoveDirection.Forward, P("B")); // 1 は位置リセット

        Assert.Equal(NotificationOutcome.Rejected, outcome);
    }

    [Fact]
    public void 指示と食い違う通知は緊急停止を送って異常にし予約を保つ()
    {
        var (travel, reservations) = MovingAlongRouteAtoD();

        var outcome = travel.OnMoveCompleted(2, MoveDirection.Backward, P("B"));

        Assert.Equal(NotificationOutcome.Fault, outcome);
        Assert.Equal(AgvTravelStatus.Error, travel.Status);
        Assert.Equal(new Pose("A", 0), travel.Position);
        Assert.Equal(3, reservations.ReservedBy(Agv1).Count); // 渡した区間（A、B、C）の予約は保つ
        Assert.Equal([new EmergencyStopCommand(3)], travel.OnCommandRequest(2));
    }

    [Fact]
    public void 手前の動作を飛ばした通知は異常にする()
    {
        var (travel, _) = MovingAlongRouteAtoD();

        var outcome = travel.OnMoveCompleted(2, MoveDirection.Forward, P("C")); // B を飛ばした

        Assert.Equal(NotificationOutcome.Fault, outcome);
        Assert.Equal(AgvTravelStatus.Error, travel.Status);
    }

    [Fact]
    public void 回転を待っているときの移動の完了は異常にする()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"));

        var outcome = travel.OnMoveCompleted(2, MoveDirection.Forward, P("D"));

        Assert.Equal(NotificationOutcome.Fault, outcome);
    }

    [Fact]
    public void 異常のときも中身の合った通知は受け付けて位置を更新するが異常のまま()
    {
        var (travel, reservations) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Backward, P("B")); // 食い違い → 異常

        var outcome = travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));

        Assert.Equal(NotificationOutcome.Accepted, outcome);
        Assert.Equal(new Pose("B", 0), travel.Position);
        Assert.Equal(AgvTravelStatus.Error, travel.Status);
        Assert.Equal(Agv1, reservations.OwnerOf(P("A"))); // 異常のときは予約を解放しない
    }

    [Fact]
    public void 異常のときに先の動作の通知が中身の合った形で届いたら手前も完了したとみなす()
    {
        // B への前進の通知が食い違って異常になったあと、C への前進の通知が届いた
        var (travel, _) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Backward, P("B"));

        var outcome = travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"));

        Assert.Equal(NotificationOutcome.Accepted, outcome);
        Assert.Equal(new Pose("C", 0), travel.Position);
        Assert.Equal(AgvTravelStatus.Error, travel.Status);
    }

    [Fact]
    public void 異常のときに中身の合わない通知が届いても緊急停止はもう一度送らない()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Backward, P("B"));
        travel.OnCommandRequest(2);

        var outcome = travel.OnMoveCompleted(2, MoveDirection.Backward, P("D"));

        Assert.Equal(NotificationOutcome.IgnoredInError, outcome); // ログに残すだけ（画面では警告しない）
        Assert.Empty(travel.OnCommandRequest(3));
    }

    [Fact]
    public void 異常のあとは位置リセットで戻れる()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Backward, P("B"));

        travel.ResetPosition(new Pose("B", 0));

        Assert.Equal(AgvTravelStatus.ResettingPosition, travel.Status);
    }

    // ---- 緊急停止とアラームクリア ----

    [Fact]
    public void 緊急停止しても予約は保つ()
    {
        var (travel, reservations) = MovingAlongRouteAtoD();

        travel.EmergencyStop();

        Assert.Equal(AgvTravelStatus.EmergencyStopped, travel.Status);
        Assert.Equal(3, reservations.ReservedBy(Agv1).Count); // 渡した区間（A、B、C）の予約は保つ
        Assert.Equal([new EmergencyStopCommand(3)], travel.OnCommandRequest(2));
    }

    [Fact]
    public void 緊急停止するとまだ渡していない動作コマンドを取り下げてアラームクリアのあとに渡し直す()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        var route = RouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"));
        travel.OnRotationCompleted(2, reportedHeading: 90); // 動作コマンド 3 を用意したが、まだ渡していない

        travel.EmergencyStop(); // 番号 4
        Assert.Equal([new EmergencyStopCommand(4)], travel.OnCommandRequest(2));

        travel.ClearAlarm(); // 番号 5
        travel.OnCommandRequest(4);
        travel.OnAlarmCleared(5);

        Assert.Equal([Motion(6, route[1])], travel.OnCommandRequest(5));
    }

    [Fact]
    public void 渡したばかりの動作コマンドはAGVが受け取っていなかったとわかれば取り下げる()
    {
        var (travel, _) = IdleAt(new Pose("A", 0));
        travel.SetRoute(RouteAtoD());
        travel.OnCommandRequest(1); // 動作コマンド 2 を渡したが、受け取ったかはまだわからない

        travel.EmergencyStop(); // 番号 3

        Assert.Equal([new EmergencyStopCommand(3)], travel.OnCommandRequest(1)); // 2 は受け取っていなかった
    }

    [Fact]
    public void 渡したばかりの動作コマンドをAGVが受け取っていたら取り下げない()
    {
        var (travel, _) = IdleAt(new Pose("A", 0));
        var route = RouteAtoD();
        travel.SetRoute(route);
        travel.OnCommandRequest(1);
        travel.EmergencyStop(); // 番号 3

        travel.OnCommandRequest(2); // 2 は受け取っていた

        var outcome = travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));
        Assert.Equal(NotificationOutcome.Accepted, outcome);
    }

    [Fact]
    public void アラームクリアの完了の通知を受けるまでは緊急停止中のまま()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.EmergencyStop();

        travel.ClearAlarm();

        Assert.Equal(AgvTravelStatus.EmergencyStopped, travel.Status);
        Assert.Equal([new EmergencyStopCommand(3), new AlarmClearCommand(4)], travel.OnCommandRequest(2));
    }

    [Fact]
    public void アラームクリアの完了を待つ間に位置のずれないエラーで止まったら前のアラームクリアの完了では解けない()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.EmergencyStop(); // 番号 3
        travel.ClearAlarm(); // 番号 4
        travel.OnCommandRequest(4);

        travel.OnAgvError(AgvErrorKind.BumperPressed); // アラームクリアのあとに、またバンパースイッチで止まった

        Assert.Equal(NotificationOutcome.IgnoredUnexpected, travel.OnAlarmCleared(4));
        Assert.Equal(AgvTravelStatus.EmergencyStopped, travel.Status);
    }

    [Fact]
    public void アラームクリアの完了の通知で走行中に戻る()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.EmergencyStop();
        travel.ClearAlarm();

        var outcome = travel.OnAlarmCleared(4);

        Assert.Equal(NotificationOutcome.Accepted, outcome);
        Assert.Equal(AgvTravelStatus.Moving, travel.Status);
    }

    [Fact]
    public void 緊急停止中に区間を終えても次の区間はアラームクリアの完了の通知を受けるまで用意しない()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        var route = RouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"));
        travel.EmergencyStop(); // 番号 3
        travel.OnCommandRequest(2);

        travel.OnRotationCompleted(2, reportedHeading: 90);
        Assert.Empty(travel.OnCommandRequest(3));

        travel.ClearAlarm(); // 番号 4
        travel.OnCommandRequest(3);
        travel.OnAlarmCleared(4);
        Assert.Equal([Motion(5, route[1])], travel.OnCommandRequest(4));
    }

    [Fact]
    public void 予期しないアラームクリアの完了の通知は無視して警告する()
    {
        var (travel, _) = MovingAlongRouteAtoD();

        var outcome = travel.OnAlarmCleared(2);

        Assert.Equal(NotificationOutcome.IgnoredUnexpected, outcome);
        Assert.Equal(AgvTravelStatus.Moving, travel.Status);
    }

    [Fact]
    public void アラームクリアのあとにまた緊急停止したら古いアラームクリアの完了は予期しない通知として無視する()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.EmergencyStop(); // 番号 3
        travel.ClearAlarm(); // 番号 4
        travel.EmergencyStop(); // 番号 5

        var outcome = travel.OnAlarmCleared(4);

        Assert.Equal(NotificationOutcome.IgnoredUnexpected, outcome);
        Assert.Equal(AgvTravelStatus.EmergencyStopped, travel.Status); // 古い完了で、緊急停止を解かない
    }

    [Fact]
    public void 待機中に緊急停止してアラームクリアすると待機中に戻る()
    {
        var (travel, _) = IdleAt(new Pose("A", 0));
        travel.EmergencyStop();
        travel.ClearAlarm();

        travel.OnAlarmCleared(3);

        Assert.Equal(AgvTravelStatus.Idle, travel.Status);
    }

    [Fact]
    public void 緊急停止していなければアラームクリアできない()
    {
        var (travel, _) = MovingAlongRouteAtoD();

        Assert.Throws<InvalidOperationException>(() => travel.ClearAlarm());
    }

    [Fact]
    public void 異常のときはアラームクリアできない()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Backward, P("B"));

        Assert.Throws<InvalidOperationException>(() => travel.ClearAlarm());
    }

    [Fact]
    public void 異常のときに緊急停止しても異常のまま()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Backward, P("B"));

        travel.EmergencyStop();

        Assert.Equal(AgvTravelStatus.Error, travel.Status);
    }

    [Fact]
    public void 位置がわからないAGVは緊急停止できない()
    {
        var travel = new AgvTravel(Agv1, new PanelReservations());

        Assert.Throws<InvalidOperationException>(() => travel.EmergencyStop());
    }

    // ---- AGV のエラー ----

    [Theory]
    [InlineData(nameof(AgvErrorKind.CrossMissed))]
    [InlineData(nameof(AgvErrorKind.CrossFalselyDetected))]
    public void 位置がずれた可能性のあるエラーは異常にする(string kindName)
    {
        var (travel, reservations) = MovingAlongRouteAtoD();

        var outcome = travel.OnAgvError(Enum.Parse<AgvErrorKind>(kindName));

        Assert.Equal(NotificationOutcome.Accepted, outcome);
        Assert.Equal(AgvTravelStatus.Error, travel.Status);
        Assert.Equal(3, reservations.ReservedBy(Agv1).Count); // 渡した区間（A、B、C）の予約は保つ
        Assert.Empty(travel.OnCommandRequest(2)); // AGV は止まっているので、緊急停止は送らない
    }

    [Theory]
    [InlineData(nameof(AgvErrorKind.BumperPressed))]
    [InlineData(nameof(AgvErrorKind.CommunicationLost))]
    [InlineData(nameof(AgvErrorKind.BatteryDepleted))]
    [InlineData(nameof(AgvErrorKind.MotorDriverError))]
    [InlineData(nameof(AgvErrorKind.HardwareError))]
    [InlineData(nameof(AgvErrorKind.ServerRequestedStop))]
    public void 位置はずれていないエラーは緊急停止中にする(string kindName)
    {
        var (travel, _) = MovingAlongRouteAtoD();

        travel.OnAgvError(Enum.Parse<AgvErrorKind>(kindName));

        Assert.Equal(AgvTravelStatus.EmergencyStopped, travel.Status);
    }

    [Fact]
    public void エラーのときもまだ渡していない動作コマンドを取り下げてアラームクリアのあとに渡し直す()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        var route = RouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"));
        travel.OnRotationCompleted(2, reportedHeading: 90); // 動作コマンド 3 を用意したが、まだ渡していない

        travel.OnAgvError(AgvErrorKind.BumperPressed);
        Assert.Empty(travel.OnCommandRequest(2));

        travel.ClearAlarm(); // 番号 4
        travel.OnCommandRequest(2);
        travel.OnAlarmCleared(4);
        Assert.Equal([Motion(5, route[1])], travel.OnCommandRequest(4));
    }

    [Fact]
    public void 異常のときに位置はずれていないエラーが届いても異常のまま()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Backward, P("B"));

        travel.OnAgvError(AgvErrorKind.BumperPressed);

        Assert.Equal(AgvTravelStatus.Error, travel.Status);
    }

    [Fact]
    public void 位置がわからないAGVのエラーはログに残すだけ()
    {
        var travel = new AgvTravel(Agv1, new PanelReservations());

        var outcome = travel.OnAgvError(AgvErrorKind.BumperPressed);

        Assert.Equal(NotificationOutcome.Logged, outcome);
        Assert.Equal(AgvTravelStatus.Unregistered, travel.Status);
    }

    // ---- 累計の走行距離 ----

    [Fact]
    public void 受け付けた前進と後退の距離を累計の走行距離に足す()
    {
        var (travel, _) = MovingAlongRouteAtoD();

        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("C"));
        travel.OnRotationCompleted(2, reportedHeading: 90);

        Assert.Equal(1600, travel.CumulativeDistanceMm);
    }

    [Fact]
    public void 受け付けなかった通知の距離は足さない()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B"));

        travel.OnMoveCompleted(2, MoveDirection.Forward, P("B")); // 重複

        Assert.Equal(800, travel.CumulativeDistanceMm);
    }

    [Fact]
    public void 異常のときに手前の動作も完了したとみなしたらその距離も足す()
    {
        var (travel, _) = MovingAlongRouteAtoD();
        travel.OnMoveCompleted(2, MoveDirection.Backward, P("B")); // 食い違い → 異常

        travel.OnMoveCompleted(2, MoveDirection.Forward, P("C")); // B への前進も完了したとみなす

        Assert.Equal(1600, travel.CumulativeDistanceMm);
    }
}
