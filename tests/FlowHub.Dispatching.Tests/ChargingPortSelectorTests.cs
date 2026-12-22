using FlowHub.Dispatching.Domain;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Tests;

public class ChargingPortSelectorTests
{
    private static readonly PanelId Near = new("P-near");
    private static readonly PanelId Middle = new("P-middle");
    private static readonly PanelId Far = new("P-far");

    private static Func<PanelId, TimeSpan?> Costs(params (PanelId Port, double Seconds)[] costs)
    {
        var map = costs.ToDictionary(c => c.Port, c => TimeSpan.FromSeconds(c.Seconds));
        return port => map.TryGetValue(port, out var cost) ? cost : null;
    }

    [Fact]
    public void 一番近い充電ポートを選ぶ()
    {
        var chosen = ChargingPortSelector.Choose(
            [Far, Near, Middle],
            isTakenByOther: _ => false,
            Costs((Near, 10), (Middle, 20), (Far, 30)));

        Assert.Equal(Near, chosen);
    }

    [Fact]
    public void 一番近い充電ポートをほかのAGVが使っていたら次に近い空いている充電ポートを選ぶ()
    {
        var chosen = ChargingPortSelector.Choose(
            [Near, Middle, Far],
            isTakenByOther: port => port == Near,
            Costs((Near, 10), (Middle, 20), (Far, 30)));

        Assert.Equal(Middle, chosen);
    }

    [Fact]
    public void 経路が見つからない充電ポートは選ばない()
    {
        var chosen = ChargingPortSelector.Choose(
            [Near, Middle],
            isTakenByOther: _ => false,
            Costs((Middle, 20)));

        Assert.Equal(Middle, chosen);
    }

    /// <summary>充電残量が充電に向かう値を下回り、行ける充電ポートがなくて待っている AGV。</summary>
    private static AgvDispatch WaitingAgv(string id, int battery)
    {
        var serial = new FlowHub.Traffic.Contracts.AgvSerialNumber(id);
        var policy = new ChargingPolicy(20, 80);
        var agv = new AgvDispatch(serial, new CarrierTypeId("CT"), policy, new AgvCharging(serial, policy));
        agv.Charging.OnBatteryChanged(battery, new AgvSituation(false, false));
        agv.Charging.WaitForPort();
        return agv;
    }

    [Fact]
    public void 空いた充電ポートを待っているAGVは充電残量が少ない順で同じなら空いたポートに近い順で同じならIDの順に探させる()
    {
        var policy = new ChargingPolicy(20, 80);
        var normal = new AgvDispatch(new("AG0009"), new CarrierTypeId("CT"), policy, new AgvCharging(new("AG0009"), policy));
        var agvs = new[] { WaitingAgv("AG0004", 15), WaitingAgv("AG0003", 10), normal, WaitingAgv("AG0002", 10), WaitingAgv("AG0001", 10) };
        var costs = new Dictionary<string, TimeSpan>
        {
            ["AG0001"] = TimeSpan.FromSeconds(30),
            ["AG0002"] = TimeSpan.FromSeconds(20),
            ["AG0003"] = TimeSpan.FromSeconds(20),
            ["AG0004"] = TimeSpan.FromSeconds(1),
        };

        var order = ChargingPortSelector.OrderWaiting(agvs, id => costs[id.Value]);

        Assert.Equal(["AG0002", "AG0003", "AG0001", "AG0004"], order.Select(id => id.Value));
    }

    [Fact]
    public void 行ける充電ポートがなければ選ばない()
    {
        var chosen = ChargingPortSelector.Choose(
            [Near],
            isTakenByOther: _ => true,
            Costs((Near, 10)));

        Assert.Null(chosen);
    }
}
