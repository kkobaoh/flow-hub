using FlowHub.Map.Contracts;

namespace FlowHub.Map.Tests;

public class MapSnapshotTests
{
    private static Panel Normal(string id) => new(new PanelId(id), PanelType.Normal, HasChargingPin: false);

    private static Panel Transfer(string id, bool chargingPin = false) =>
        new(new PanelId(id), PanelType.Transfer, chargingPin);

    private static Panel Standby(string id, bool chargingPin = false) =>
        new(new PanelId(id), PanelType.Standby, chargingPin);

    private static Panel Special(string id, int? loweringHeading = 45, bool chargingPin = false) =>
        new(new PanelId(id), PanelType.SpecialTransfer, chargingPin) { CarrierLoweringHeading = loweringHeading is { } h ? LoweringHeading.At(new Heading(h)) : LoweringHeading.None };

    private static Connection Connect(string from, string to, int distanceMm = 800, int heading = 0, bool oneWay = false) =>
        new(new PanelId(from), new PanelId(to), distanceMm, new Heading(heading), oneWay);

    private static MapValidationErrorCode[] ErrorCodes(MapSnapshotResult result) =>
        [.. result.Errors.Select(e =>
        {
            Assert.DoesNotMatch("[ぁ-んァ-ヶ一-龠「」（）、。]", e.EnglishMessage); // 英語の文に、日本語が混ざらない
            return e.Code;
        })];

    // ---- 行き止まりのパネルの向き（位置リセット。plan.md AS-5） ----

    [Fact]
    public void 行き止まりのパネルに入ってくる向きはつながりの向きでつながりが逆向きなら反対の向き()
    {
        // SB ─ A ─ T（つながりは A→SB を 270度、A→T を 90度、T→… は逆向きに書いたもの）
        var map = MapSnapshot.Create(
            [Standby("SB"), Normal("A"), Transfer("T")],
            [Connect("A", "SB", heading: 270), Connect("T", "A", heading: 270)]).Snapshot;

        Assert.Equal(new Heading(270), map.EntryHeadingOf(new PanelId("SB")));
        Assert.Equal(new Heading(90), map.EntryHeadingOf(new PanelId("T")));
    }

    [Fact]
    public void 行き止まりのパネルには入ってくる向きでだけ置けほかのパネルにはどの向きでも置ける()
    {
        var map = MapSnapshot.Create([Standby("SB"), Normal("A")], [Connect("A", "SB", heading: 270)]).Snapshot;

        Assert.True(map.AllowsHeadingAt(new PanelId("SB"), new Heading(270)));
        Assert.False(map.AllowsHeadingAt(new PanelId("SB"), new Heading(90)));
        Assert.True(map.AllowsHeadingAt(new PanelId("A"), new Heading(90)));
        Assert.True(map.AllowsHeadingAt(new PanelId("A"), new Heading(180)));
    }

    [Fact]
    public void 行き止まりでないパネルに入ってくる向きを聞くのは誤り()
    {
        var map = MapSnapshot.Create([Standby("SB"), Normal("A")], [Connect("A", "SB", heading: 270)]).Snapshot;

        Assert.Throws<ArgumentException>(() => map.EntryHeadingOf(new PanelId("A")));
        Assert.Throws<ArgumentException>(() => map.EntryHeadingOf(new PanelId("Z")));
    }

    // ---- 特殊消耗品受け渡しパネル ----

    [Fact]
    public void 特殊消耗品受け渡しパネルは並べてつなげられ行き止まりではない()
    {
        // A ─ X1 ─ X2 ─ B（X1、X2 は特殊消耗品受け渡しパネル。間に通常パネルを挟まずにつながる）
        var result = MapSnapshot.Create(
            [Normal("A"), Special("X1"), Special("X2", loweringHeading: 300), Normal("B")],
            [Connect("A", "X1", heading: 90), Connect("X1", "X2", heading: 90), Connect("X2", "B", heading: 90)]);

        Assert.True(result.IsValid);
        Assert.False(result.Snapshot!.Panels[1].IsDeadEnd);
        Assert.Equal(LoweringHeading.At(new Heading(300)), result.Snapshot.Panels[2].CarrierLoweringHeading);
    }

    [Fact]
    public void 特殊消耗品受け渡しパネルにはキャリアを下ろす角度が要る()
    {
        var result = MapSnapshot.Create([Normal("A"), Special("X", loweringHeading: null)], [Connect("A", "X")]);

        Assert.Equal([MapValidationErrorCode.MissingCarrierLoweringHeading], ErrorCodes(result));
    }

    [Fact]
    public void 特殊消耗品受け渡しパネルには充電ピンを設置できない()
    {
        var result = MapSnapshot.Create([Normal("A"), Special("X", chargingPin: true)], [Connect("A", "X")]);

        Assert.Equal([MapValidationErrorCode.ChargingPinOnSpecialTransferPanel], ErrorCodes(result));
    }

    [Fact]
    public void ほかの種類のパネルにはキャリアを下ろす角度を設定できない()
    {
        var transfer = Transfer("T") with { CarrierLoweringHeading = LoweringHeading.At(new Heading(90)) };

        var result = MapSnapshot.Create([Normal("A"), transfer], [Connect("A", "T")]);

        Assert.Equal([MapValidationErrorCode.CarrierLoweringHeadingOnOtherPanel], ErrorCodes(result));
    }

    [Fact]
    public void 正しいマップからスナップショットを作れる()
    {
        // A ─ B ─ T（受け渡し、充電ピンあり）
        //     │
        //     S（待機）
        var panels = new[] { Normal("A"), Normal("B"), Transfer("T", chargingPin: true), Standby("S") };
        var connections = new[]
        {
            Connect("A", "B", heading: 0),
            Connect("B", "T", heading: 0),
            Connect("B", "S", heading: 270),
        };

        var result = MapSnapshot.Create(panels, connections);

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
        Assert.Equal(panels, result.Snapshot!.Panels);
        Assert.Equal(connections, result.Snapshot.Connections);
    }

    [Fact]
    public void パネルのIDは重複できない()
    {
        var result = MapSnapshot.Create([Normal("A"), Normal("A")], []);

        Assert.False(result.IsValid);
        Assert.False(result.IsValid);
        Assert.Equal([MapValidationErrorCode.DuplicatePanelId], ErrorCodes(result));
    }

    [Fact]
    public void つながりは存在するパネルどうしでなければならない()
    {
        var result = MapSnapshot.Create([Normal("A")], [Connect("A", "X")]);

        Assert.Equal([MapValidationErrorCode.UnknownPanel], ErrorCodes(result));
    }

    [Fact]
    public void パネルを自分自身につなげない()
    {
        var result = MapSnapshot.Create([Normal("A")], [Connect("A", "A")]);

        Assert.Equal([MapValidationErrorCode.SelfConnection], ErrorCodes(result));
    }

    [Theory]
    [InlineData("A", "B")]
    [InlineData("B", "A")]
    public void 同じパネルの組を二重につなげない(string from, string to)
    {
        var result = MapSnapshot.Create([Normal("A"), Normal("B")], [Connect("A", "B"), Connect(from, to, heading: 180)]);

        Assert.Equal([MapValidationErrorCode.DuplicateConnection], ErrorCodes(result));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-800)]
    public void 距離は正の値でなければならない(int distanceMm)
    {
        var result = MapSnapshot.Create([Normal("A"), Normal("B")], [Connect("A", "B", distanceMm: distanceMm)]);

        Assert.Equal([MapValidationErrorCode.NonPositiveDistance], ErrorCodes(result));
    }

    [Fact]
    public void 通常パネルには充電ピンを設置できない()
    {
        var panel = new Panel(new PanelId("A"), PanelType.Normal, HasChargingPin: true);

        var result = MapSnapshot.Create([panel], []);

        Assert.Equal([MapValidationErrorCode.ChargingPinOnNormalPanel], ErrorCodes(result));
    }

    [Fact]
    public void 受け渡しパネルと待機パネルには充電ピンを設置できる()
    {
        var result = MapSnapshot.Create(
            [Normal("A"), Transfer("T", chargingPin: true), Standby("S", chargingPin: true)],
            [Connect("A", "T", heading: 0), Connect("A", "S", heading: 90)]);

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData(PanelType.Transfer)]
    [InlineData(PanelType.Standby)]
    public void 受け渡しパネルと待機パネルは行き止まりでつながりは1つだけ(PanelType type)
    {
        var deadEnd = new Panel(new PanelId("D"), type, HasChargingPin: false);

        var result = MapSnapshot.Create(
            [Normal("A"), Normal("B"), deadEnd],
            [Connect("A", "D", heading: 0), Connect("D", "B", heading: 0)]);

        Assert.Equal([MapValidationErrorCode.DeadEndMustHaveSingleConnection], ErrorCodes(result));
    }

    [Theory]
    [InlineData(PanelType.Transfer)]
    [InlineData(PanelType.Standby)]
    public void 受け渡しパネルと待機パネルはどこかにつながっていなければならない(PanelType type)
    {
        var deadEnd = new Panel(new PanelId("D"), type, HasChargingPin: false);

        var result = MapSnapshot.Create([deadEnd], []);

        Assert.Equal([MapValidationErrorCode.DeadEndMustHaveSingleConnection], ErrorCodes(result));
    }

    [Fact]
    public void 受け渡しパネルと待機パネルの隣は通常パネルでなければならない()
    {
        var result = MapSnapshot.Create([Transfer("T"), Standby("S")], [Connect("T", "S")]);

        Assert.Equal(
            [MapValidationErrorCode.DeadEndMustConnectToNormalPanel, MapValidationErrorCode.DeadEndMustConnectToNormalPanel],
            ErrorCodes(result));
    }

    [Fact]
    public void 受け渡しパネルと待機パネルへのつながりは一方通行にできない()
    {
        // 前進で入り、後退で出るため、両方向に通れる必要がある
        var result = MapSnapshot.Create([Normal("A"), Transfer("T")], [Connect("A", "T", oneWay: true)]);

        // T から出られないので「行き来できない」の違反も出る
        Assert.Contains(MapValidationErrorCode.OneWayToDeadEnd, ErrorCodes(result));
    }

    [Fact]
    public void 違反はすべてまとめて返す()
    {
        var result = MapSnapshot.Create(
            [Normal("A"), Normal("A"), new Panel(new PanelId("B"), PanelType.Normal, HasChargingPin: true)],
            [Connect("A", "X")]);

        Assert.Equal(
            [
                MapValidationErrorCode.DuplicatePanelId,
                MapValidationErrorCode.ChargingPinOnNormalPanel,
                MapValidationErrorCode.UnknownPanel,
            ],
            ErrorCodes(result));
    }

    [Fact]
    public void 違反にはどのパネルかがわかるメッセージが付く()
    {
        var result = MapSnapshot.Create([Normal("A")], [Connect("A", "X")]);

        Assert.Contains("X", result.Errors.Single().Message, StringComparison.Ordinal);
    }

    [Fact]
    public void スナップショットは作ったあとに元のリストを変えても影響を受けない()
    {
        var panels = new List<Panel> { Normal("A") };

        var snapshot = MapSnapshot.Create(panels, []).Snapshot!;
        panels.Add(Normal("B"));

        Assert.Single(snapshot.Panels);
    }
}
