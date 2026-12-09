using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// コマンドの番号を、再起動しても続きから数えられるように保存することのテスト（docs/domain.md「動作コマンドの受信の確認」）。
/// 番号は、頼まれた AGV だけでなく、処理の中で番号が進んだ AGV すべてのぶんを保存する。
/// </summary>
/// <remarks>十字路：N →(180度) M →(180度) S と、E →(270度) M →(270度) W が、M で交わる。</remarks>
public class CommandNumberSaveTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly string[] Panels = ["N", "M", "S", "E", "W"];

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Start;
    }

    private sealed class IgnoringPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    private static PanelId P(string id) => new(id);

    private static (TrafficService Service, InMemoryCommandNumberStore Numbers) Create()
    {
        var store = InMemoryMap.Create();
        store.Publish(MapSnapshot.Create(
            Panels.Select(id => new Panel(P(id), PanelType.Normal, false)),
            [
                new Connection(P("N"), P("M"), 800, new Heading(180), OneWay: false),
                new Connection(P("M"), P("S"), 800, new Heading(180), OneWay: false),
                new Connection(P("E"), P("M"), 800, new Heading(270), OneWay: false),
                new Connection(P("M"), P("W"), 800, new Heading(270), OneWay: false),
            ]).Snapshot!);
        var numbers = new InMemoryCommandNumberStore();
        return (TrafficFactory.Create(store, new IgnoringPublisher(), new FixedTimeProvider(), commandNumbers: numbers), numbers);
    }

    private static async Task ReadyAsync(TrafficService service, AgvSerialNumber agv, Pose pose)
    {
        service.RegisterAgv(agv, new MotionProfile(500, 250, 90));
        await service.ResetPositionAsync(agv, pose, None);
        await service.HandleCommandRequestAsync(agv, -1, None);
        await service.HandlePositionResetCompletedAsync(agv, 1, None);
    }

    private static async Task<MotionCommand?> MotionOf(TrafficService service, AgvSerialNumber agv, long lastReceived) =>
        (await service.HandleCommandRequestAsync(agv, lastReceived, None)).OfType<MotionCommand>().SingleOrDefault();

    [Fact]
    public async Task 動かす頼みで渡した区間の番号を保存する()
    {
        var (service, numbers) = Create();
        using var _ = service;
        await ReadyAsync(service, Agv1, new Pose("N", 180));

        await service.MoveAgvAsync(Agv1, P("S"), MoveDeadline.None, "transport-1", None);

        var motion = await MotionOf(service, Agv1, lastReceived: 1);
        Assert.NotNull(motion);
        Assert.Equal(motion.Number + 1, numbers.NextNumberOf(Agv1));
    }

    [Fact]
    public async Task ほかのAGVの処理の中で渡した区間の番号も保存する()
    {
        var (service, numbers) = Create();
        using var _ = service;
        await ReadyAsync(service, Agv1, new Pose("N", 180));
        await ReadyAsync(service, Agv2, new Pose("E", 270));
        // AG0002 が先に十字路を通り、AG0001 はそれを待つ
        await service.MoveAgvAsync(Agv2, P("W"), MoveDeadline.At(Start), "transport-2", None);
        await service.MoveAgvAsync(Agv1, P("S"), MoveDeadline.At(Start.AddMinutes(10)), "transport-1", None);
        Assert.Null(await MotionOf(service, Agv1, lastReceived: 1)); // まだ渡していない

        // AG0002 が走り終えると、その処理の後始末で、AG0001 に区間を渡す
        var received = 1L;
        while (await MotionOf(service, Agv2, received) is { } motion)
        {
            received = motion.Number;
            foreach (var step in motion.Steps)
            {
                await (step switch
                {
                    ForwardCommand forward => service.HandleMoveCompletedAsync(Agv2, motion.Number, MoveDirection.Forward, forward.To, None),
                    RotateCommand rotate => service.HandleRotationCompletedAsync(Agv2, motion.Number, rotate.Heading, None),
                    _ => throw new InvalidOperationException($"想定していない動作です：{step}"),
                });
            }
        }

        var waiting = await MotionOf(service, Agv1, lastReceived: 1);
        Assert.NotNull(waiting);
        Assert.Equal(waiting.Number + 1, numbers.NextNumberOf(Agv1)); // AG0001 自身の処理はまだ走っていない
    }
}
