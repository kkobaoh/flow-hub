using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// サーバーを再起動したとき、AGV の位置、パネルの予約、渡した区間を戻すことのテスト
/// （docs/domain/system.md「外部とのやり取りと、再起動の決まり」。2026-12-10 に決定。D1）。
/// 走っている途中だった AGV は、渡した区間を走り切ってよく、その通り道は予約したまま。
/// </summary>
/// <remarks>十字路：N →(180度) M →(180度) S と、E →(270度) M →(270度) W が、M で交わる。</remarks>
public class TravelRestoreTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly CancellationToken None = CancellationToken.None;

    private static PanelId P(string id) => new(id);

    /// <summary>再起動しても残る保存場所（番号と走行）。同じものを渡して作り直すと「再起動した」になる。</summary>
    private sealed class Stores
    {
        public InMemoryCommandNumberStore Numbers { get; } = new();

        public InMemoryAgvTravelStore Travels { get; } = new();

        public TrafficService Start() =>
            TrafficFactory.Create(TrafficFactory.Crossroads(), new IgnoringPublisher(), TrafficFactory.Clock(), commandNumbers: Numbers, travels: Travels);
    }

    /// <summary>AG0001 を N から S へ向かわせ、渡した区間（N → M → S）の最初の前進（M に着いた）まで走らせる。</summary>
    private static async Task<MotionCommand> RunHalfwayAsync(TrafficService service)
    {
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.MoveAgvAsync(Agv1, P("S"), MoveDeadline.None, "transport-1", None);
        var motion = (await service.HandleCommandRequestAsync(Agv1, 1, None)).OfType<MotionCommand>().Single();
        Assert.Equal(NotificationOutcome.Accepted, await service.HandleMoveCompletedAsync(Agv1, motion.Number, MoveDirection.Forward, P("M"), None));
        return motion;
    }

    [Fact]
    public async Task 再起動しても走っている途中のAGVの位置と予約を戻す()
    {
        var stores = new Stores();
        using (var before = stores.Start())
        {
            await RunHalfwayAsync(before);
        }

        using var after = stores.Start();
        after.RegisterAgv(Agv1, TrafficFactory.Motion);

        var view = after.GetAgv(Agv1);
        Assert.Equal(AgvPosition.At(P("M"), new Heading(180)), view.Position);
        Assert.Equal([P("M"), P("S")], view.ReservedPanels.OrderBy(p => p.Value, StringComparer.Ordinal));
        Assert.Equal(AgvState.Moving, view.State);
    }

    [Fact]
    public async Task 再起動のあと渡した区間を走り切ったら着いたパネルのほかの予約を外す()
    {
        var stores = new Stores();
        MotionCommand motion;
        using (var before = stores.Start())
        {
            motion = await RunHalfwayAsync(before);
        }

        using var after = stores.Start();
        after.RegisterAgv(Agv1, TrafficFactory.Motion);

        Assert.Equal(NotificationOutcome.Accepted, await after.HandleMoveCompletedAsync(Agv1, motion.Number, MoveDirection.Forward, P("S"), None));
        var view = after.GetAgv(Agv1);
        Assert.Equal(AgvPosition.At(P("S"), new Heading(180)), view.Position);
        Assert.Equal([P("S")], view.ReservedPanels);
        Assert.Equal(AgvState.Idle, view.State);
    }

    [Fact]
    public async Task 再起動のあとほかのAGVを戻した通り道へ位置リセットさせない()
    {
        var stores = new Stores();
        using (var before = stores.Start())
        {
            await RunHalfwayAsync(before);
        }

        using var after = stores.Start();
        after.RegisterAgv(Agv1, TrafficFactory.Motion);
        after.RegisterAgv(Agv2, TrafficFactory.Motion);

        Assert.False(await after.ResetPositionAsync(Agv2, new KnownAgvPosition(new PanelId("S"), new Heading(180)), None));
    }

    [Fact]
    public async Task 再起動の前に受け付けた完了がもう一度届いても重なりとして捨てる()
    {
        var stores = new Stores();
        MotionCommand motion;
        using (var before = stores.Start())
        {
            motion = await RunHalfwayAsync(before);
        }

        using var after = stores.Start();
        after.RegisterAgv(Agv1, TrafficFactory.Motion);

        Assert.Equal(NotificationOutcome.IgnoredDuplicate, await after.HandleMoveCompletedAsync(Agv1, motion.Number, MoveDirection.Forward, P("M"), None));
        Assert.Equal(AgvState.Moving, after.GetAgv(Agv1).State);
    }

    [Fact]
    public async Task 再起動の前にまだ受け取っていなかった区間は再起動のあとに渡す()
    {
        var stores = new Stores();
        using (var before = stores.Start())
        {
            await before.ReadyAgvAsync(Agv1, new Pose("N", 180));
            await before.MoveAgvAsync(Agv1, P("S"), MoveDeadline.None, "transport-1", None);
            Assert.Equal(3, before.GetAgv(Agv1).ReservedPanels.Count); // 区間を渡した（予約した）ところで、AGV が取りに来る前に再起動する
        }

        using var after = stores.Start();
        after.RegisterAgv(Agv1, TrafficFactory.Motion);

        var motion = Assert.IsType<MotionCommand>(Assert.Single(await after.HandleCommandRequestAsync(Agv1, 1, None)));
        Assert.Equal([new ForwardCommand(800, P("M")), new ForwardCommand(800, P("S"))], motion.Steps);
        Assert.Empty(await after.HandleCommandRequestAsync(Agv1, motion.Number, None)); // 受け取った
    }

    [Fact]
    public async Task 待機中のAGVは位置と今いるパネルの予約を戻す()
    {
        var stores = new Stores();
        using (var before = stores.Start())
        {
            await before.ReadyAgvAsync(Agv1, new Pose("E", 270));
        }

        using var after = stores.Start();
        after.RegisterAgv(Agv1, TrafficFactory.Motion);

        var view = after.GetAgv(Agv1);
        Assert.Equal(AgvPosition.At(P("E"), new Heading(270)), view.Position);
        Assert.Equal([P("E")], view.ReservedPanels);
        Assert.Equal(AgvState.Idle, view.State);
    }

    [Fact]
    public async Task 位置がわからないまま再起動したら位置はわからないまま()
    {
        var stores = new Stores();
        using (var before = stores.Start())
        {
            before.RegisterAgv(Agv1, TrafficFactory.Motion);
        }

        using var after = stores.Start();
        after.RegisterAgv(Agv1, TrafficFactory.Motion);

        Assert.Equal(AgvPosition.Unknown, after.GetAgv(Agv1).Position);
    }
}
