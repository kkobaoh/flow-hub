using FlowHub.Dispatching.Contracts;
using FlowHub.Dispatching.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Tests;

/// <summary>
/// 登録した AGV ごとの配車の情報（<see cref="AgvDispatch"/>）の、状態の変え方のテスト。
/// </summary>
public class AgvDispatchTests
{
    private static readonly AgvSerialNumber Id = new("AG0001");
    private static readonly ChargingPolicy Policy = new(20, 80);
    private static readonly AgvSituation IdleElsewhere = new(OnChargingPinPanel: false, HasActiveTransport: false);

    private static AgvDispatch NewAgv() => new(Id, new CarrierTypeId("CT"), Policy, new AgvCharging(Id, Policy));

    private static Transport NewTransport(long id) => new(
        new TransportId(id),
        new TransportRequest(
            "ToolPlanning",
            ["C-1"],
            new TransferPoint(new PanelId("S"), "station-1"),
            new TransferPoint(new PanelId("D"), "device-1"),
            new CarrierTypeId("CT"),
            TransportPriority.Unranked,
            new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero)));

    [Fact]
    public void キャリアの種類を置き換える()
    {
        var agv = NewAgv();

        agv.ChangeCarrier(new CarrierTypeId("CT2"));

        Assert.Equal(new CarrierTypeId("CT2"), agv.Carrier);
    }

    [Fact]
    public void 充電の値を置き換えると充電の判断にも効く()
    {
        var agv = NewAgv();
        var policy = new ChargingPolicy(60, 90);

        agv.ChangePolicy(policy);

        Assert.Equal(policy, agv.Policy);
        Assert.Equal(policy, agv.Charging.Policy);
        Assert.Equal(ChargingDecision.FindPort, agv.Charging.OnBatteryChanged(50, IdleElsewhere));
    }

    private static AgvView ViewAt(string panel, AgvState state) =>
        new(Id, AgvPosition.At(new PanelId(panel), new Heading(0)), state, CarrierRaised: true, CumulativeDistanceMm: 0);

    [Fact]
    public void 通信が切れているおそれのあるAGVは空いているものにしない()
    {
        var agv = NewAgv();
        agv.Charging.OnBatteryChanged(90, IdleElsewhere);

        var reachable = agv.CandidateFrom(ViewAt("A", AgvState.Idle));
        var silent = agv.CandidateFrom(ViewAt("A", AgvState.Idle) with { ContactMaybeLost = true });

        Assert.True(reachable!.IsIdle);
        Assert.False(silent!.IsIdle);
    }

    [Fact]
    public void 通信が切れているおそれのあるAGVは急ぎの搬送へ付け替えない()
    {
        var agv = NewAgv();
        agv.Charging.OnBatteryChanged(90, IdleElsewhere);
        var transport = NewTransport(1);
        transport.Assign(Id);
        agv.Assign(transport, released: null);

        var reachable = agv.CandidateFrom(ViewAt("A", AgvState.Moving));
        var silent = agv.CandidateFrom(ViewAt("A", AgvState.Moving) with { ContactMaybeLost = true });

        Assert.True(reachable!.Reassignable);
        Assert.False(silent!.Reassignable);
    }

    [Fact]
    public void 搬送を割り当てると割り当てている搬送になる()
    {
        var agv = NewAgv();
        var transport = NewTransport(1);
        transport.Assign(Id);

        agv.Assign(transport, released: null);

        Assert.Same(transport, agv.Active);
    }

    [Fact]
    public void 付け替えでは外した搬送の代わりに割り当てる()
    {
        var agv = NewAgv();
        var first = NewTransport(1);
        first.Assign(Id);
        agv.Assign(first, released: null);
        var urgent = NewTransport(2);
        urgent.Assign(Id);

        agv.Assign(urgent, released: first);

        Assert.Same(urgent, agv.Active);
    }

    [Fact]
    public void 割り当てている搬送があるのに外した搬送と違えば割り当てない()
    {
        var agv = NewAgv();
        var first = NewTransport(1);
        first.Assign(Id);
        agv.Assign(first, released: null);
        var second = NewTransport(2);
        second.Assign(Id);

        Assert.Throws<InvalidOperationException>(() => agv.Assign(second, released: null));
        Assert.Same(first, agv.Active);
    }

    [Fact]
    public void ほかのAGVに割り当てた搬送は割り当てない()
    {
        var agv = NewAgv();
        var transport = NewTransport(1);
        transport.Assign(new AgvSerialNumber("AG0002"));

        Assert.Throws<InvalidOperationException>(() => agv.Assign(transport, released: null));
        Assert.Null(agv.Active);
    }

    [Fact]
    public void 搬送を終えると割り当てを外し積んだままかを覚える()
    {
        var agv = NewAgv();
        var transport = NewTransport(1);
        transport.Assign(Id);
        agv.Assign(transport, released: null);

        agv.FinishTransport(stillLoaded: true);

        Assert.Null(agv.Active);
        Assert.True(agv.Loaded);

        agv.FinishTransport(stillLoaded: false);

        Assert.False(agv.Loaded);
    }
}
