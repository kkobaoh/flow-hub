using FlowHub.BuildingBlocks;
using FlowHub.Map.Contracts;
using FlowHub.Routing;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Traffic.Domain;
using FlowHub.Traffic.Infrastructure;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Tests;

/// <summary>
/// 交通整理の DB（AGV の種類、AGV、コマンドの番号）のテスト。メモリ上の SQLite を使う。
/// </summary>
public sealed class TrafficStoreTests : IDisposable
{
    private static readonly AgvSerialNumber Agv = new("AG0001");
    private static readonly AgvMotion Motion = new(500, 250, 90);

    private readonly SqliteConnection _connection = new("Data Source=:memory:");

    public TrafficStoreTests() => _connection.Open();

    public void Dispose() => _connection.Dispose();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>同じ接続を使うので、開き直すと「次に起動したとき」と同じになる。</summary>
    private Task<ITrafficStore> OpenAsync() =>
        TrafficDatabase.OpenAsync(
            builder => builder.UseSqlite(_connection),
            (context, cancellationToken) => context.Database.EnsureCreatedAsync(cancellationToken),
            Token);

    private static IMapEditor Map() =>
        TrafficFactory.MapOf([new Panel(new PanelId("A"), PanelType.Normal, false)], []);

    private static TrafficService Service(ICommandNumberStore numbers)
    {
        var service = TrafficFactory.Create(Map(), new IgnoringPublisher(), TrafficFactory.Clock(), numbers);
        service.RegisterAgv(Agv, Motion);
        return service;
    }

    // ---- AGV の種類 ----

    private static AgvTypeSettings TypeOf(string id, string name, double forward = 500, bool special = false) => new(id, name, new AgvMotion(forward, 250, 90), special);

    [Fact]
    public async Task 種類をIDと名前で加えて読み同じIDや同じ名前は断る()
    {
        var store = await OpenAsync();

        Assert.Equal(AgvTypeSaveResult.Saved, await store.AddAgvTypeAsync(TypeOf("small", "小さい AGV"), Token));
        Assert.Equal(AgvTypeSaveResult.IdTaken, await store.AddAgvTypeAsync(TypeOf("small", "別の名前"), Token));
        Assert.Equal(AgvTypeSaveResult.NameTaken, await store.AddAgvTypeAsync(TypeOf("large", "小さい AGV"), Token));
        await store.AddAgvTypeAsync("old", Motion, Token); // 名前を省いたら、ID を名前にする

        Assert.Equal([TypeOf("old", "old"), TypeOf("small", "小さい AGV")], await (await OpenAsync()).LoadAgvTypesAsync(Token));
    }

    [Fact]
    public async Task 種類の名前と値を変えられ同じ名前やない種類は断る()
    {
        var store = await OpenAsync();
        await store.AddAgvTypeAsync(TypeOf("small", "小さい"), Token);
        await store.AddAgvTypeAsync(TypeOf("large", "大きい"), Token);

        Assert.Equal(AgvTypeSaveResult.Saved, await store.UpdateAgvTypeAsync(TypeOf("small", "小型", forward: 800, special: true), Token));
        Assert.Equal(AgvTypeSaveResult.NameTaken, await store.UpdateAgvTypeAsync(TypeOf("small", "大きい"), Token));
        Assert.Equal(AgvTypeSaveResult.NotFound, await store.UpdateAgvTypeAsync(TypeOf("none", "なし"), Token));

        Assert.Equal(TypeOf("small", "小型", forward: 800, special: true), (await store.LoadAgvTypesAsync(Token)).Single(t => t.Id == "small"));
    }

    [Fact]
    public async Task 使うAGVがない種類だけを消せる()
    {
        var store = await OpenAsync();
        await store.AddAgvTypeAsync(TypeOf("small", "小さい"), Token);
        await store.AddAgvTypeAsync(TypeOf("large", "大きい"), Token);
        await store.AddAgvAsync(Agv, "small", Token);

        Assert.Equal(AgvTypeDeleteResult.InUse, await store.DeleteAgvTypeAsync("small", Token));
        Assert.Equal(AgvTypeDeleteResult.Deleted, await store.DeleteAgvTypeAsync("large", Token));
        Assert.Equal(AgvTypeDeleteResult.NotFound, await store.DeleteAgvTypeAsync("large", Token));
        Assert.Equal([Agv], await store.AgvsOfTypeAsync("small", Token));
    }

    [Fact]
    public async Task 種類の値を変えたら動いているAGVの速さと走れるかを変える()
    {
        var service = Service(await OpenAsync());
        var before = service.GetAgv(Agv);

        service.UpdateAgvMotion(Agv, new AgvMotion(1000, 500, 180), canTravelSpecialTransfer: true);

        Assert.Equal(before with { CanTravelSpecialTransfer = true }, service.GetAgv(Agv)); // 位置や状態は変えない
        Assert.Equal(new AgvMotion(1000, 500, 180).ToMotionProfile(), service.MotionOf(Agv));
    }

    [Fact]
    public async Task 登録してあるAGVと使う種類をIDの順に読む()
    {
        var store = await OpenAsync();
        await store.AddAgvTypeAsync("small", Motion, Token);
        await store.AddAgvAsync(new AgvSerialNumber("AG0002"), "small", Token);
        await store.AddAgvAsync(Agv, "small", Token);

        Assert.Equal([new TrafficAgvRegistration(Agv, AgvTypeChoice.Of("small")), new TrafficAgvRegistration(new AgvSerialNumber("AG0002"), AgvTypeChoice.Of("small"))], await store.LoadAgvRegistrationsAsync(Token));
    }

    [Fact]
    public async Task 種類を決めないままAGVを登録しあとから種類を入れられ消せる()
    {
        var store = await OpenAsync();
        await store.AddAgvTypeAsync("small", Motion, Token);

        await store.AddUnconfiguredAgvAsync(Agv, Token);
        await store.AddUnconfiguredAgvAsync(Agv, Token); // 2回目は何もしない
        Assert.Equal([new TrafficAgvRegistration(Agv, AgvTypeChoice.Undecided)], await store.LoadAgvRegistrationsAsync(Token));
        Assert.Empty(await store.LoadAgvsAsync(Token)); // 種類が決まるまでは、動かす AGV に入れない
        Assert.Equal(ControlStatus.Detached, store.StatusOf(Agv));

        await store.SetAgvTypeAsync(Agv, "small", Token);
        Assert.Equal([new AgvConfiguration(Agv, Motion)], await store.LoadAgvsAsync(Token));

        await store.RemoveAgvAsync(Agv, Token);
        Assert.Empty(await store.LoadAgvRegistrationsAsync(Token));
    }

    [Fact]
    public void 切り離しのAGVだけを動かすAGVから外せる()
    {
        var statuses = new InMemoryControlStatusStore();
        statuses.Save(new AgvSerialNumber("AG0002"), ControlStatus.Detached);
        using var service = TrafficFactory.Create(Map(), new IgnoringPublisher(), TrafficFactory.Clock(), controlStatuses: statuses);
        service.RegisterAgv(Agv, Motion); // 保存していなければオート
        service.RegisterAgv(new AgvSerialNumber("AG0002"), Motion);

        Assert.Equal(AgvUnregisterResult.NotDetached, service.UnregisterAgv(Agv));
        Assert.Equal(AgvUnregisterResult.Unregistered, service.UnregisterAgv(new AgvSerialNumber("AG0002")));
        Assert.Equal(AgvUnregisterResult.NotFound, service.UnregisterAgv(new AgvSerialNumber("AG0002")));
        Assert.DoesNotContain(service.ListAgvs(), a => a.Id == new AgvSerialNumber("AG0002"));
    }

    // ---- コマンドの番号 ----

    [Fact]
    public async Task コマンドの番号は再起動しても続きから数える()
    {
        var store = await OpenAsync();
        using (var first = Service(store))
        {
            await first.ResetPositionAsync(Agv, new KnownAgvPosition(new PanelId("A"), new Heading(0)), Token);
            Assert.Equal(1, Assert.Single(await first.HandleCommandRequestAsync(Agv, -1, Token)).Number);
        }

        using var second = Service(await OpenAsync());
        await second.ResetPositionAsync(Agv, new KnownAgvPosition(new PanelId("A"), new Heading(0)), Token);

        Assert.Equal(2, Assert.Single(await second.HandleCommandRequestAsync(Agv, -1, Token)).Number);
    }

    [Fact]
    public async Task まだ番号を付けたことのないAGVは1から数える()
    {
        var store = await OpenAsync();

        Assert.Equal(1, store.NextNumberOf(Agv));
    }

    [Fact]
    public async Task AGVの登録を消してもコマンドの番号は消さず登録し直したら続きから数える()
    {
        var store = await OpenWithAgvAsync();
        store.Save(Agv, 42);

        await store.RemoveAgvAsync(Agv, Token);
        await store.AddAgvAsync(Agv, "small", Token);

        Assert.Equal(42, (await OpenAsync()).NextNumberOf(Agv));
    }

    [Fact]
    public void DBを使わないときは番号を覚えない()
    {
        var numbers = new InMemoryCommandNumberStore();
        numbers.Save(Agv, 5);

        Assert.Equal(5, numbers.NextNumberOf(Agv));
        Assert.Equal(1, new InMemoryCommandNumberStore().NextNumberOf(Agv));
    }

    // ---- AGV の種類と AGV ----

    [Fact]
    public async Task 登録したAGVを種類の速さと一緒に読む()
    {
        var store = await OpenAsync();
        await store.AddAgvTypeAsync("small", Motion, Token);
        await store.AddAgvAsync(Agv, "small", Token);

        var agvs = await (await OpenAsync()).LoadAgvsAsync(Token);

        Assert.Equal([new AgvConfiguration(Agv, Motion)], agvs);
    }

    [Fact]
    public async Task AGVの種類ごとに特殊消耗品受け渡しパネルを走れるかを読み省略したら走れない()
    {
        var store = await OpenAsync();
        await store.AddAgvTypeAsync("special", Motion, canTravelSpecialTransfer: true, Token);
        await store.AddAgvTypeAsync("small", Motion, Token);
        await store.AddAgvAsync(new AgvSerialNumber("AGV-S"), "special", Token);
        await store.AddAgvAsync(Agv, "small", Token);

        var agvs = await (await OpenAsync()).LoadAgvsAsync(Token);

        Assert.Equal(
            [new AgvConfiguration(Agv, Motion), new AgvConfiguration(new AgvSerialNumber("AGV-S"), Motion, CanTravelSpecialTransfer: true)],
            agvs);
    }

    [Fact]
    public async Task 何も登録していなければ空()
    {
        var store = await OpenAsync();

        Assert.True(await store.IsEmptyAsync(Token));
        Assert.Empty(await store.LoadAgvsAsync(Token));
    }

    [Fact]
    public async Task 登録されていない種類のAGVは登録できない()
    {
        var store = await OpenAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.AddAgvAsync(Agv, "unknown", Token));
    }

    // ---- コントロールステータス ----

    /// <summary>AG0001 を DB に登録して、保存場所を開く。</summary>
    private async Task<ITrafficStore> OpenWithAgvAsync()
    {
        var store = await OpenAsync();
        await store.AddAgvTypeAsync("small", Motion, Token);
        await store.AddAgvAsync(Agv, "small", Token);
        return store;
    }

    /// <summary>コマンドの番号とコントロールステータスを DB に保存する交通整理（起動したときと同じ）。</summary>
    private static TrafficService ServiceWithStatuses(ITrafficStore store)
    {
        var service = TrafficFactory.Create(Map(), new IgnoringPublisher(), TrafficFactory.Clock(), store, controlStatuses: store);
        service.RegisterAgv(Agv, Motion);
        return service;
    }

    /// <summary>切り離しから、位置を指定してオートに戻す（位置リセットの完了まで）。</summary>
    private static async Task AttachAsync(TrafficService service)
    {
        await service.ChangeControlStatusAsync(Agv, ControlStatus.Auto, PositionReset.To(new PanelId("A"), new Heading(0)), Token);
        var reset = Assert.Single(await service.HandleCommandRequestAsync(Agv, -1, Token));
        await service.HandlePositionResetCompletedAsync(Agv, reset.Number, Token);
    }

    [Fact]
    public async Task 新しく登録したAGVは切り離しから始める()
    {
        using var service = ServiceWithStatuses(await OpenWithAgvAsync());

        Assert.Equal(ControlStatus.Detached, service.GetAgv(Agv).Control);
    }

    [Fact]
    public async Task コントロールステータスは再起動しても残る()
    {
        var store = await OpenWithAgvAsync();
        using (var first = ServiceWithStatuses(store))
        {
            await AttachAsync(first);
            await first.ChangeControlStatusAsync(Agv, ControlStatus.Locked, PositionReset.None, Token);
        }

        using var second = ServiceWithStatuses(await OpenAsync());

        Assert.Equal(ControlStatus.Locked, second.GetAgv(Agv).Control);
    }

    [Fact]
    public async Task 切り離しから戻す位置リセットが済んだら保存する()
    {
        var store = await OpenWithAgvAsync();
        using (var first = ServiceWithStatuses(store))
        {
            await AttachAsync(first);
        }

        using var second = ServiceWithStatuses(await OpenAsync());

        Assert.Equal(ControlStatus.Auto, second.GetAgv(Agv).Control);
    }

    [Fact]
    public async Task 切り離しから戻す位置リセットの完了の前に再起動したら切り離しのまま()
    {
        var store = await OpenWithAgvAsync();
        using (var first = ServiceWithStatuses(store))
        {
            await first.ChangeControlStatusAsync(Agv, ControlStatus.Auto, PositionReset.To(new PanelId("A"), new Heading(0)), Token);
        }

        using var second = ServiceWithStatuses(await OpenAsync());

        Assert.Equal(ControlStatus.Detached, second.GetAgv(Agv).Control);
    }

    [Fact]
    public void DBを使わないときはコントロールステータスを覚えずオートから始める()
    {
        var statuses = new InMemoryControlStatusStore();
        statuses.Save(Agv, ControlStatus.Locked);

        Assert.Equal(ControlStatus.Locked, statuses.StatusOf(Agv));
        Assert.Equal(ControlStatus.Auto, new InMemoryControlStatusStore().StatusOf(Agv));
    }

    // ---- 走行（位置、予約、渡した区間） ----

    [Fact]
    public async Task 走行はまとめて残し再起動しても読める()
    {
        var store = await OpenAsync();
        var other = new AgvSerialNumber("AG0002");
        store.SaveTravels(new Dictionary<AgvSerialNumber, string> { [Agv] = "{\"a\":1}", [other] = "{\"b\":2}" });
        store.SaveTravels(new Dictionary<AgvSerialNumber, string> { [Agv] = "{\"a\":3}" });

        var reopened = await OpenAsync();

        var travels = reopened.LoadTravels();
        Assert.Equal(2, travels.Count);
        Assert.Equal("{\"a\":3}", travels[Agv]);
        Assert.Equal("{\"b\":2}", travels[other]);
    }

    [Fact]
    public async Task AGVの登録を消すと走行も消す()
    {
        var store = await OpenWithAgvAsync();
        store.SaveTravels(new Dictionary<AgvSerialNumber, string> { [Agv] = "{}" });

        await store.RemoveAgvAsync(Agv, Token);

        Assert.Empty((await OpenAsync()).LoadTravels());
    }

    [Fact]
    public async Task DBに残した走行を再起動のあとに戻す()
    {
        var store = await OpenWithAgvAsync();
        using (var first = TrafficFactory.Create(Map(), new IgnoringPublisher(), TrafficFactory.Clock(), store, controlStatuses: store, travels: store))
        {
            first.RegisterAgv(Agv, Motion);
            await AttachAsync(first);
        }

        var reopened = await OpenAsync();
        using var second = TrafficFactory.Create(Map(), new IgnoringPublisher(), TrafficFactory.Clock(), reopened, controlStatuses: reopened, travels: reopened);
        second.RegisterAgv(Agv, Motion);

        var view = second.GetAgv(Agv);
        Assert.Equal(AgvPosition.At(new PanelId("A"), new Heading(0)), view.Position);
        Assert.Equal([new PanelId("A")], view.ReservedPanels);
    }
}
