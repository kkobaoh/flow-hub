using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Domain;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// どかす動きの切り替え（<c>SetEvacuationEnabledAsync</c>）と、搬送のあるなし（<c>SetHasTransportAsync</c>）を変えたあとの様子のテスト。
/// 計画を立て直してどかすこと自体は <see cref="TrafficStopHandlingTests"/> で確かめている。
/// </summary>
/// <remarks>
/// N →(180度) M →(180度) S の通路の M に、行き先のない AG0002 がいる。M の東（90度）に待機パネル P。AG0001 は N にいて、S へ向かう。
/// </remarks>
public class EvacuationSwitchTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;

    /// <summary>AG0001（N）と AG0002（M）が待機中。全台の経路の計画の頼みを残す。</summary>
    private static async Task<(TrafficService Service, RecordingPlanner Planner)> BlockedCorridorAsync(ICommandNumberStore? numbers = null)
    {
        var clock = new FakeTimeProvider(Start);
        var planner = new RecordingPlanner(clock);
        var service = TrafficFactory.Create(TrafficFactory.CorridorWithStandby(), new IgnoringPublisher(), clock, fleetPlanner: planner, commandNumbers: numbers);
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("M", 90));
        return (service, planner);
    }

    private static Task<MoveResult> MoveAgv1ToSouthAsync(TrafficService service) =>
        service.MoveAgvAsync(Agv1, new PanelId("S"), MoveDeadline.At(Start), "transport-1", None);

    private static async Task<MotionCommand?> MotionOf(TrafficService service, AgvSerialNumber agv) =>
        (await service.HandleCommandRequestAsync(agv, 1, None)).OfType<MotionCommand>().SingleOrDefault();

    [Fact]
    public async Task どかす動きを戻して計画を立て直したらコマンドを待っている要求を起こす()
    {
        var (service, _) = await BlockedCorridorAsync();
        using var _1 = service;
        await service.SetEvacuationEnabledAsync(false, None);
        await MoveAgv1ToSouthAsync(service);
        Assert.Null(await MotionOf(service, Agv2)); // 渡すコマンドはまだない
        var changed = service.NextChangeAsync(Agv2);

        await service.SetEvacuationEnabledAsync(true, None);

        await changed.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.NotNull(await MotionOf(service, Agv2));
    }

    [Fact]
    public async Task 搬送がなくなって計画を立て直したらコマンドを待っている要求を起こす()
    {
        var (service, _) = await BlockedCorridorAsync();
        using var _1 = service;
        await service.SetHasTransportAsync(Agv2, true, None);
        await MoveAgv1ToSouthAsync(service);
        Assert.Null(await MotionOf(service, Agv2)); // 渡すコマンドはまだない
        var changed = service.NextChangeAsync(Agv2);

        await service.SetHasTransportAsync(Agv2, false, None);

        await changed.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.NotNull(await MotionOf(service, Agv2));
    }

    [Fact]
    public async Task どかす動きを戻して渡した区間の番号を保存する()
    {
        var numbers = new InMemoryCommandNumberStore();
        var (service, _) = await BlockedCorridorAsync(numbers);
        using var _1 = service;
        await service.SetEvacuationEnabledAsync(false, None);
        await MoveAgv1ToSouthAsync(service);

        await service.SetEvacuationEnabledAsync(true, None);

        var motion = await MotionOf(service, Agv2);
        Assert.NotNull(motion);
        Assert.Equal(motion.Number + 1, numbers.NextNumberOf(Agv2)); // 再起動しても、続きから数えられる
    }

    [Fact]
    public async Task 搬送がなくなって渡した区間の番号を保存する()
    {
        var numbers = new InMemoryCommandNumberStore();
        var (service, _) = await BlockedCorridorAsync(numbers);
        using var _1 = service;
        await service.SetHasTransportAsync(Agv2, true, None);
        await MoveAgv1ToSouthAsync(service);

        await service.SetHasTransportAsync(Agv2, false, None);

        var motion = await MotionOf(service, Agv2);
        Assert.NotNull(motion);
        Assert.Equal(motion.Number + 1, numbers.NextNumberOf(Agv2)); // 再起動しても、続きから数えられる
    }

    [Fact]
    public async Task どかす動きを今と同じ値にしても計画を立て直さず待っている要求も起こさない()
    {
        var (service, planner) = await BlockedCorridorAsync();
        using var _1 = service;
        await service.SetEvacuationEnabledAsync(false, None);
        await MoveAgv1ToSouthAsync(service);
        planner.Requests.Clear();
        var changed = service.NextChangeAsync(Agv2);

        await service.SetEvacuationEnabledAsync(false, None);

        Assert.Empty(planner.Requests);
        Assert.False(changed.IsCompleted);
        Assert.Null(await MotionOf(service, Agv2)); // 止めたまま
    }

    [Fact]
    public async Task 搬送のあるなしを今と同じ値にしても計画を立て直さず待っている要求も起こさない()
    {
        var (service, planner) = await BlockedCorridorAsync();
        using var _1 = service;
        await service.SetHasTransportAsync(Agv2, true, None);
        await MoveAgv1ToSouthAsync(service);
        planner.Requests.Clear();
        var changed = service.NextChangeAsync(Agv2);

        await service.SetHasTransportAsync(Agv2, true, None);

        Assert.Empty(planner.Requests);
        Assert.False(changed.IsCompleted);
        Assert.Null(await MotionOf(service, Agv2)); // どかさないまま
    }

    [Fact]
    public async Task どかす動きを止めても渡してあるどかす区間は取り下げない()
    {
        var (service, _) = await BlockedCorridorAsync();
        using var _1 = service;
        await MoveAgv1ToSouthAsync(service);
        var evacuation = await MotionOf(service, Agv2); // P へどかす区間を渡した

        await service.SetEvacuationEnabledAsync(false, None);

        Assert.Equal<TravelCommand>([new ForwardCommand(800, new PanelId("P"))], evacuation!.Steps);
        Assert.Equal(evacuation, await MotionOf(service, Agv2)); // 受け取っていなくても、同じ区間をもう一度渡す
    }

    [Fact]
    public async Task 登録していないAGVの搬送のあるなしは覚えられない()
    {
        var (service, _) = await BlockedCorridorAsync();
        using var _1 = service;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetHasTransportAsync(new AgvSerialNumber("AG0009"), true, None));
    }

    /// <summary>AG0001（N）が S へ向かい、AG0002（M）が待機中。寄り道を頼める計画と、公開されたイベントを残す。</summary>
    private static async Task<(TrafficService Service, DetourOnDemandPlanner Planner, RecordingPublisher Events)> DetourReadyAsync()
    {
        var clock = new FakeTimeProvider(Start);
        var planner = new DetourOnDemandPlanner(clock);
        var events = new RecordingPublisher();
        var service = TrafficFactory.Create(TrafficFactory.CorridorWithStandby(), events, clock, fleetPlanner: planner);
        await service.ReadyAgvAsync(Agv1, new Pose("N", 180));
        await service.ReadyAgvAsync(Agv2, new Pose("M", 90));
        await MoveAgv1ToSouthAsync(service);
        events.Clear();
        planner.DetourFor = Agv1; // 次に計画を立て直したら、AG0001 を寄り道させる
        return (service, planner, events);
    }

    [Fact]
    public async Task 搬送のあるなしを変えて計画を立て直したら後始末で起きたことを知らせる()
    {
        var (service, _, events) = await DetourReadyAsync();
        using var _1 = service;

        await service.SetHasTransportAsync(Agv2, true, None);

        Assert.Equal(Agv1, Assert.Single(events.Published.OfType<AgvDetoured>()).Agv);
    }

    [Fact]
    public async Task どかす動きを切り替えて計画を立て直したら後始末で起きたことを知らせる()
    {
        var (service, _, events) = await DetourReadyAsync();
        using var _1 = service;

        await service.SetEvacuationEnabledAsync(false, None);

        Assert.Equal(Agv1, Assert.Single(events.Published.OfType<AgvDetoured>()).Agv);
    }

    [Fact]
    public async Task 搬送の移動を頼むと搬送があることを覚えて動かしその計画は移動だけのときと同じ回数で立てる()
    {
        var (moveOnly, movePlanner) = await BlockedCorridorAsync();
        using var _1 = moveOnly;
        movePlanner.Requests.Clear();
        var expected = await MoveAgv1ToSouthAsync(moveOnly);
        var expectedMotion = await MotionOf(moveOnly, Agv1);

        var (service, planner) = await BlockedCorridorAsync();
        using var _2 = service;
        planner.Requests.Clear();

        var result = await service.MoveAgvForTransportAsync(Agv1, new PanelId("S"), MoveDeadline.At(Start), "transport-1", None);

        Assert.Equal(expected, result);
        Assert.Equal(movePlanner.Requests.Count, planner.Requests.Count); // 搬送があることを知らせるだけの、計画の立て直しをしない
        Assert.Equal(expectedMotion, await MotionOf(service, Agv1));
        planner.Requests.Clear();
        await service.SetHasTransportAsync(Agv1, true, None);
        Assert.Empty(planner.Requests); // 搬送があることは、もう覚えている（同じ値なので、立て直さない）
    }

    [Fact]
    public async Task 搬送の移動でもう行き先にいたら搬送があることを覚えて計画を立て直す()
    {
        var (service, planner) = await BlockedCorridorAsync();
        using var _1 = service;
        planner.Requests.Clear();
        var changed = service.NextChangeAsync(Agv2);

        var result = await service.MoveAgvForTransportAsync(Agv2, new PanelId("M"), MoveDeadline.At(Start), "transport-2", None);

        Assert.Equal(MoveResult.AlreadyThere, result);
        Assert.NotEmpty(planner.Requests); // どかしてよいかが変わったので、立て直す（搬送があることを知らせたときと同じ）
        planner.Requests.Clear();
        await service.SetHasTransportAsync(Agv2, true, None);
        Assert.Empty(planner.Requests);
        Assert.False(changed.IsFaulted);
    }
}
