using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.PathPlanning.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// タイマーの処理で起きた例外を、組み立てがつないだ口へ知らせることのテスト（docs/domain/system.md「イベントを受けた処理が失敗したとき」と同じ扱い。やり直さない）。
/// </summary>
/// <remarks>
/// 一本道 P1 →(0度) P2 →(0度) P3 で、AG0001 は P1 から P3 へ、AG0002 は P3 から P1 へ向かい、待ちの輪になる（<see cref="CrossingPlanner"/>）。
/// 待ちの輪が続いたときのタイマーで計画を立て直すところで、計画の部品に例外を起こさせる。
/// </remarks>
public class TrafficTimerFailureTests
{
    private static readonly AgvSerialNumber Agv1 = new("AG0001");
    private static readonly AgvSerialNumber Agv2 = new("AG0002");
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken None = CancellationToken.None;
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(10);

    private static PanelId P(string id) => new(id);

    private static IMapEditor Line() =>
        TrafficFactory.MapOf(
            [
                new Panel(P("P1"), PanelType.Normal, false),
                new Panel(P("P2"), PanelType.Normal, false),
                new Panel(P("P3"), PanelType.Normal, false),
                new Panel(P("S"), PanelType.Standby, false),
            ],
            [
                new Connection(P("P1"), P("P2"), 800, new Heading(0), OneWay: false),
                new Connection(P("P2"), P("P3"), 800, new Heading(0), OneWay: false),
                new Connection(P("P2"), P("S"), 800, new Heading(90), OneWay: false),
            ]);

    private static async Task<(TrafficService Service, FakeTimeProvider Clock, FailingPlanner Planner)> CrossingAsync()
    {
        var clock = new FakeTimeProvider(Start);
        var planner = new FailingPlanner(new CrossingPlanner(Agv1, Agv2));
        var service = TrafficFactory.Create(Line(), new RecordingPublisher(), clock, planning: new TrafficPlanningOptions { WaitCycleDelay = Delay }, fleetPlanner: planner);
        await service.ReadyAgvAsync(Agv1, new Pose("P1", 0));
        await service.ReadyAgvAsync(Agv2, new Pose("P3", 180));
        await service.MoveAgvAsync(Agv1, P("P3"), MoveDeadline.At(Start.AddMinutes(30)), "transport-1", None);
        await service.MoveAgvAsync(Agv2, P("P1"), MoveDeadline.None, "charge-2", None);
        return (service, clock, planner);
    }

    [Fact]
    public async Task タイマーの処理で例外が起きたらどの処理かを添えてつないだ口へ知らせる()
    {
        var (service, clock, planner) = await CrossingAsync();
        using var _1 = service;
        var failures = new List<(string Work, Exception Exception)>();
        service.AttachTimerFailures((work, exception) =>
        {
            failures.Add((work, exception));
            return Task.CompletedTask;
        });
        planner.Fails = true;

        clock.Advance(Delay);
        await service.WhenTimersIdleAsync();

        var failure = Assert.Single(failures);
        Assert.Contains("待ちの輪", failure.Work, StringComparison.Ordinal);
        Assert.IsType<InvalidOperationException>(failure.Exception);
    }

    [Fact]
    public async Task タイマーの処理で例外が起きても自動ではやり直さない()
    {
        var (service, clock, planner) = await CrossingAsync();
        using var _1 = service;
        var failures = 0;
        service.AttachTimerFailures((_, _) =>
        {
            failures++;
            return Task.CompletedTask;
        });
        planner.Fails = true;

        clock.Advance(Delay);
        await service.WhenTimersIdleAsync();
        var calls = planner.Calls;
        clock.Advance(Delay);
        await service.WhenTimersIdleAsync();

        Assert.Equal(1, failures);
        Assert.Equal(calls, planner.Calls);
    }

    // ---- 失敗のあと（plan.md FX-11） ----

    [Fact]
    public async Task タイマーの処理で例外が起きたら知らせたあとに組み立ての後始末を呼ぶ()
    {
        var (service, clock, planner) = await CrossingAsync();
        using var _1 = service;
        var calls = new List<string>();
        service.AttachTimerFailures((_, _) =>
        {
            calls.Add("failure");
            return Task.CompletedTask;
        });
        service.AttachAfterBackgroundWork(_ =>
        {
            calls.Add("after");
            return Task.CompletedTask;
        });
        planner.Fails = true;

        clock.Advance(Delay);
        await service.WhenTimersIdleAsync();

        Assert.Equal(["failure", "after"], calls);
    }

    [Fact]
    public async Task タイマーのあとのロックの中の後始末が途中で失敗しても知らせたあとに組み立ての後始末を呼ぶ()
    {
        var clock = new FakeTimeProvider(Start);
        var publisher = new WaitCycleFailingPublisher();
        var service = TrafficFactory.Create(Line(), publisher, clock, planning: new TrafficPlanningOptions { WaitCycleDelay = Delay }, fleetPlanner: new CrossingPlanner(Agv1, Agv2));
        using var _1 = service;
        await service.ReadyAgvAsync(Agv1, new Pose("P1", 0));
        await service.ReadyAgvAsync(Agv2, new Pose("P3", 180));
        await service.MoveAgvAsync(Agv1, P("P3"), MoveDeadline.At(Start.AddMinutes(30)), "transport-1", None);
        await service.MoveAgvAsync(Agv2, P("P1"), MoveDeadline.None, "charge-2", None);
        var calls = new List<string>();
        service.AttachTimerFailures((_, _) =>
        {
            calls.Add("failure");
            return Task.CompletedTask;
        });
        service.AttachAfterBackgroundWork(_ =>
        {
            calls.Add("after");
            return Task.CompletedTask;
        });

        clock.Advance(Delay); // 待ちの輪を知らせるところ（後始末の中）で公開に失敗する
        await service.WhenTimersIdleAsync();

        Assert.Equal(["failure", "after"], calls);
    }

    [Fact]
    public async Task タイマーの処理が失敗したあとの組み立ての後始末はロックを外してから呼ぶ()
    {
        var (service, clock, planner) = await CrossingAsync();
        using var _1 = service;
        var called = new TaskCompletionSource();
        service.AttachTimerFailures((_, _) => Task.CompletedTask);
        service.AttachAfterBackgroundWork(async _ =>
        {
            try
            {
                // ロックを持ったまま呼ばれていたら、ここで取れずに時間切れになる
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                await service.HandlePositionRequestAsync(Agv1, timeout.Token);
                called.SetResult();
            }
            catch (OperationCanceledException exception)
            {
                called.SetException(exception);
            }
        });
        planner.Fails = true;

        clock.Advance(Delay);

        await called.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task 待ちの輪の見張りが失敗で止まったら決めた間隔のあとにもう一度確かめて見張りを続ける()
    {
        var (service, clock, planner) = await CrossingAsync();
        using var _1 = service;
        service.AttachTimerFailures((_, _) => Task.CompletedTask);
        planner.Fails = true;
        clock.Advance(Delay); // 計画を立て直すところで失敗する
        await service.WhenTimersIdleAsync();
        planner.Fails = false;
        var afterFailure = planner.Calls;

        clock.Advance(Delay); // もう一度確かめる（失敗した立て直しは、やり直さない）
        await service.WhenTimersIdleAsync();
        var afterRecheck = planner.Calls;
        clock.Advance(Delay); // 輪が続いていたので、見張りを続けて立て直す
        await service.WhenTimersIdleAsync();

        Assert.Equal(afterFailure, afterRecheck);
        Assert.True(planner.Calls > afterRecheck);
    }
}

/// <summary>待ちの輪の知らせ（<see cref="WaitCycleDetected"/>）だけを、公開できずに例外にする（タイマーの後始末の失敗のテスト用）。</summary>
internal sealed class WaitCycleFailingPublisher : IEventPublisher
{
    public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
        where TEvent : IIntegrationEvent =>
        integrationEvent is WaitCycleDetected ? throw new InvalidOperationException("公開できません（テストの偽物）。") : Task.CompletedTask;
}

/// <summary>計画の部品の包み。<see cref="Fails"/> のあいだは、計画せずに例外にする（タイマーの処理の失敗のテスト用）。</summary>
internal sealed class FailingPlanner(IPathPlanner inner) : IPathPlanner
{
    public bool Fails { get; set; }

    /// <summary>計画を頼まれた回数（失敗したものも含む）。</summary>
    public int Calls { get; private set; }

    public PlanningResult Plan(PlanningRequest request)
    {
        Calls++;
        return Fails ? throw new InvalidOperationException("計画できません（テストの偽物）。") : inner.Plan(request);
    }
}
