using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// AGV が GET してきたときに、登録していない AGV を、種類を決めないまま登録することのテスト。
/// 保存できなかったら、覚えたことを取り消す（次の GET で、また登録を試す）。
/// </summary>
public class AgvContactTests
{
    private static readonly AgvSerialNumber Known = new("AG0001");
    private static readonly AgvSerialNumber Newcomer = new("AG0009");

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task 登録していないAGVがGETしてきたら種類を決めないまま保存してから知らせ2回目は何もしない()
    {
        var store = new SwitchableAutoRegistrationStore();
        var events = new RecordingPublisher();
        using var service = TrafficFactory.Create(TrafficFactory.Crossroads(), events, TrafficFactory.Clock(), autoRegistrations: store);

        var first = await service.ContactAsync(Newcomer, Token);
        var second = await service.ContactAsync(Newcomer, Token);

        Assert.Equal((AgvLinkContact.Unconfigured, AgvLinkContact.Unconfigured), (first, second));
        Assert.True(service.IsUnconfigured(Newcomer));
        Assert.Equal([Newcomer], store.Added);
        Assert.Equal(Newcomer, Assert.IsType<AgvAutoRegistered>(Assert.Single(events.Published)).Agv);
    }

    [Fact]
    public async Task 動かすAGVがGETしてきても登録も知らせもしない()
    {
        var store = new SwitchableAutoRegistrationStore();
        var events = new RecordingPublisher();
        using var service = TrafficFactory.Create(TrafficFactory.Crossroads(), events, TrafficFactory.Clock(), autoRegistrations: store);
        await service.ReadyAgvAsync(Known, new Pose("N", 180));
        events.Clear();

        var contact = await service.ContactAsync(Known, Token);

        Assert.Equal(AgvLinkContact.Registered, contact);
        Assert.False(service.IsUnconfigured(Known));
        Assert.Empty(store.Added);
        Assert.Empty(events.Published);
    }

    [Fact]
    public async Task 保存に失敗したら覚えたことを取り消して知らせず次のGETでまた登録を試す()
    {
        var store = new SwitchableAutoRegistrationStore { Fails = true };
        var events = new RecordingPublisher();
        using var service = TrafficFactory.Create(TrafficFactory.Crossroads(), events, TrafficFactory.Clock(), autoRegistrations: store);

        await Assert.ThrowsAsync<IOException>(() => service.ContactAsync(Newcomer, Token));

        Assert.False(service.IsUnconfigured(Newcomer)); // 覚えたままだと、次の GET で保存を試さなくなる
        Assert.Empty(events.Published);

        store.Fails = false;
        Assert.Equal(AgvLinkContact.Unconfigured, await service.ContactAsync(Newcomer, Token));

        Assert.True(service.IsUnconfigured(Newcomer));
        Assert.Equal([Newcomer], store.Added);
        Assert.Equal(Newcomer, Assert.IsType<AgvAutoRegistered>(Assert.Single(events.Published)).Agv);
    }
}
