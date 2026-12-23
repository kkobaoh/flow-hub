using FlowHub.Api.Composition.Screens;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Tests;

/// <summary>画面へ送るワークの形（所在）のテスト。</summary>
public class WorksViewTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(DeviceWorkPhase.Processing, "processing")]
    [InlineData(DeviceWorkPhase.Finished, "finished")]
    public void 装置の上のワークは装置と段階を送る(DeviceWorkPhase phase, string expected)
    {
        var device = new DeviceSerialNumber("FR0001");
        var recipe = new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(device, new DeviceDataName("d"))])]);
        var stage = new WorkDesignated(recipe, new WorkSizeId("12インチ"), WorkPriority.None, 0);
        var work = new WorkRecord(new WorkNumber(1), new WorkId("W-1"), WorkForm.Framed, new OnDevice(device, phase), WorkEntrySource.Loader(new LoaderSerialNumber("LD0001")), At, At, stage);

        var wire = WorkWire.From(work);

        Assert.Equal(new WorkLocationWire("device", null, "FR0001", expected), wire.Location);
    }

    [Fact]
    public void AGVの中のワークは積んだ搬送を所在不明のワークはわけを送る()
    {
        var device = new DeviceSerialNumber("FR0001");
        var recipe = new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(device, new DeviceDataName("d"))])]);
        var stage = new WorkDesignated(recipe, new WorkSizeId("12インチ"), WorkPriority.None, 0);
        WorkRecord At(WorkLocation location) => new(new WorkNumber(1), new WorkId("W-1"), WorkForm.Framed, location, WorkEntrySource.Loader(new LoaderSerialNumber("LD0001")), At0, At0, stage);

        Assert.Equal(new WorkLocationWire("agv", null, Transport: 7), WorkWire.From(At(new InAgv(new TransportId(7)))).Location);
        Assert.Equal(new WorkLocationWire("unknown", null, Reason: "restartedOnAgv"), WorkWire.From(At(new WorkLocationUnknown(WorkLostReason.RestartedOnAgv))).Location);
    }

    [Fact]
    public void 入庫のもとはローダーか装置かとシリアルナンバーを送る()
    {
        var device = new DeviceSerialNumber("FR0001");
        WorkRecord From(WorkEntrySource source) =>
            new(new WorkNumber(1), new WorkId("W-1"), WorkForm.Framed, new OnDevice(device, DeviceWorkPhase.Processing), source, At0, At0, new WorkDesignated(new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(device, new DeviceDataName("d"))])]), new WorkSizeId("12インチ"), WorkPriority.None, 0));

        Assert.Equal(new WorkEntrySourceWire("loader", "LD0001"), WorkWire.From(From(WorkEntrySource.Loader(new LoaderSerialNumber("LD0001")))).EntrySource);
        Assert.Equal(new WorkEntrySourceWire("device", "FR0001"), WorkWire.From(From(WorkEntrySource.Device(device))).EntrySource);
    }

    [Fact]
    public void 所在を直すときに選べるローダーと装置を送る()
    {
        var state = WorksScreenState.Empty with { Loaders = [new LoaderSerialNumber("LD0001")], Devices = [new DeviceSerialNumber("FR0001")] };

        var snapshot = WorksSnapshot.From(1, state);

        Assert.Equal(["LD0001"], snapshot.Loaders);
        Assert.Equal(["FR0001"], snapshot.Devices);
    }

    [Fact]
    public void 上位が入庫の前に指定して覚えているものを受けた順に送る()
    {
        var state = WorksScreenState.Empty with
        {
            PendingDesignations =
            [
                new HostCellPendingDesignation(new HostCommandId("D-1"), new WorkId("W-9"), R1.Id, new WorkSizeId("12インチ"), WorkPriority.Rank(2), At0),
                new HostCellPendingDesignation(new HostCommandId("D-2"), new WorkId("W-8"), R1.Id, new WorkSizeId("8インチ"), WorkPriority.None, At0.AddMinutes(1)),
            ],
        };

        Assert.Equal(
            [new PendingDesignationWire("W-9", "R1", "12インチ", 2, At0), new PendingDesignationWire("W-8", "R1", "8インチ", null, At0.AddMinutes(1))],
            WorksSnapshot.From(1, state).PendingDesignations);
        Assert.NotEqual(WorksScreenState.Empty, state); // 覚えた・当てたら、画面へ送り直す
    }

    // ---- 上位と連携しているとき：ワークの中身は上位が持つので、画面へ送らない（扱うのは ID と場所だけ） ----

    private static readonly DeviceSerialNumber Fr1 = new("FR0001");
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly Recipe R1 = new(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(Fr1, new DeviceDataName("d"))]), new RecipeStep([new RecipeStepDevice(Fr1, new DeviceDataName("e"))])]);

    /// <summary>レシピ R1 を指定して、工程を1つ終えたワーク（モードを変えて残った記録。上位と連携しているあいだは、中身を送らない）。</summary>
    private static WorkRecord Designated(WorkLocation location) =>
        new(new WorkNumber(1), new WorkId("W-1"), WorkForm.Framed, location, WorkEntrySource.Loader(Ld1), At0, At0.AddMinutes(1), new WorkDesignated(R1, new WorkSizeId("12インチ"), WorkPriority.Rank(2), 1));

    private static WorksScreenState HostHolds(params WorkRecord[] works) =>
        new(works, [R1.Id], [new WorkSizeId("12インチ")]) { Loaders = [Ld1], Devices = [Fr1], DesignationSource = DesignationSource.Upstream, WorkContents = WorkContentsHolder.Host };

    [Theory]
    [InlineData(DeviceWorkPhase.Processing)]
    [InlineData(DeviceWorkPhase.Finished)]
    public void 上位と連携しているときはワークの中身を送らず装置の上は場所だけを送る(DeviceWorkPhase phase)
    {
        var snapshot = WorksSnapshot.From(3, HostHolds(Designated(new OnDevice(Fr1, phase))));

        // 段階・レシピ・サイズ・優先度・工程の数・装置の上の加工の段階は、送らない。ID、仮の ID か、所在、形、入庫のもと、時刻は送る
        Assert.Equal(
            [new WorkWire("W-1", false, new WorkLocationWire("device", null, "FR0001", "notTracked"), "framed", new WorkEntrySourceWire("loader", "LD0001"), "heldByHost", null, null, null, 0, 0, At0, At0.AddMinutes(1))],
            snapshot.Works);

        // レシピの一覧、サイズの一覧、入庫の指定をするもとも、送らない
        Assert.Empty(snapshot.Recipes);
        Assert.Empty(snapshot.Sizes);
        Assert.Equal("heldByHost", snapshot.DesignationSource);
        Assert.True(snapshot.ContentsHeldByHost);
        Assert.Equal("byHost", snapshot.ScreenDesignation);

        // 所在を直すときに選べるローダーと装置は、送る（現場の操作）
        Assert.Equal(["LD0001"], snapshot.Loaders);
        Assert.Equal(["FR0001"], snapshot.Devices);
    }

    [Fact]
    public void 上位と連携しているときも要確認と装置のほかの所在はそのまま送る()
    {
        WorkLocationWire LocationOf(WorkLocation location) => WorksSnapshot.From(1, HostHolds(Designated(location))).Works.Single().Location;

        Assert.Equal(new WorkLocationWire("device", null, "FR0001", "needsCheck"), LocationOf(new OnDevice(Fr1, DeviceWorkPhase.NeedsCheck))); // 要確認は出す
        Assert.Equal(new WorkLocationWire("loader", "LD0001"), LocationOf(new OnLoader(Ld1)));
        Assert.Equal(new WorkLocationWire("agv", null, Transport: 7), LocationOf(new InAgv(new TransportId(7))));
        Assert.Equal(new WorkLocationWire("unknown", null, Reason: "idMismatch"), LocationOf(new WorkLocationUnknown(WorkLostReason.IdMismatch)));
    }

    [Fact]
    public void このシステムがワークの中身を持つときは今までどおり中身を送る()
    {
        var state = HostHolds(Designated(new OnDevice(Fr1, DeviceWorkPhase.Finished))) with { WorkContents = WorkContentsHolder.System };

        var snapshot = WorksSnapshot.From(1, state);

        var work = Assert.Single(snapshot.Works);
        Assert.Equal(("designated", "R1", "12インチ", 2, 1, 2, "finished"), (work.Stage, work.Recipe, work.Size, work.Priority, work.CompletedSteps, work.TotalSteps, work.Location.Phase));
        Assert.Equal(["R1"], snapshot.Recipes);
        Assert.Equal(["12インチ"], snapshot.Sizes);
        Assert.Equal(("upstream", false), (snapshot.DesignationSource, snapshot.ContentsHeldByHost));
    }

    [Fact]
    public void ワークの中身をだれが持つかが変わったら画面へ送り直す()
    {
        var system = HostHolds() with { WorkContents = WorkContentsHolder.System };

        Assert.NotEqual(system, HostHolds());
        Assert.NotEqual(WorksSnapshot.From(1, system), WorksSnapshot.From(1, HostHolds()));
    }

    [Fact]
    public void 上位と連携しているときは搬送で運んでいるワークもIDだけを送る()
    {
        var record = Designated(new OnLoader(Ld1));

        var known = TransportWorkView.Of("W-1", record);
        var heldByHost = known.WithoutContents();

        Assert.Equal(new TransportWorkView("W-1", "R1", 1, 2), known);
        Assert.False(known.ContentsHeldByHost);
        Assert.Equal(("W-1", null, 0, 0, true), (heldByHost.Id, heldByHost.Recipe, heldByHost.CompletedSteps, heldByHost.TotalSteps, heldByHost.ContentsHeldByHost));
        Assert.NotEqual(TransportWorkView.Of("W-1", null), heldByHost); // レシピを指定していないワーク（中身を知っていて、まだない）とは、見分けられる
    }

    [Fact]
    public void 上位と連携しているときは設定の画面へレシピの一覧と入庫の指定をするもとを送らない()
    {
        var consumables = new FlowHub.Consumables.Contracts.ConsumablesConfigurationView([], [], [], []);
        var configuration = new ScreenConfiguration(consumables, [new WorkSizeId("12インチ")], [])
        {
            Recipes = [R1],
            DesignationSource = DesignationSource.Upstream,
            DeviceWorkSettings = [new DeviceWorkSetting(Fr1, WorkForm.Bare, WorkForm.Framed, 1)],
        };

        var system = ConfigurationSnapshot.From(1, configuration);
        var host = ConfigurationSnapshot.From(1, configuration with { WorkContents = WorkContentsHolder.Host });

        Assert.Equal(["R1"], system.Recipes.Select(r => r.Id));
        Assert.Equal("upstream", system.WorkDesignationSource);
        Assert.Empty(host.Recipes);
        Assert.Equal("heldByHost", host.WorkDesignationSource);

        // 運ぶために要る設定（装置のワークの設定、ワークのサイズ）は、送る
        Assert.Equal(["12インチ"], host.WorkSizes);
        Assert.Equal("FR0001", Assert.Single(host.DeviceWorkSettings).SerialNumber);
        Assert.NotEqual(configuration, configuration with { WorkContents = WorkContentsHolder.Host });
    }

    private static readonly DateTimeOffset At0 = new(2026, 12, 9, 9, 0, 0, TimeSpan.Zero);
}
