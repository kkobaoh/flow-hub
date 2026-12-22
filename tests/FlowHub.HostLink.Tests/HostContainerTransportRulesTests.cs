using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.HostLink.Domain;
using FlowHub.Map.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.HostLink.Tests;

/// <summary>上位からの入れ物の搬送の頼みを、受けるか断るかの判断（消耗品のスタンダード）。</summary>
public sealed class HostContainerTransportRulesTests
{
    private static readonly HostCommandId C1 = new("C-1");
    private static readonly ContainerId P1 = new("P-1");
    private static readonly PlateTypeId Blade = new("BLADE");
    private static readonly PlateTypeId Board = new("BOARD");
    private static readonly ContainerPlace St1 = ContainerPlace.Station(new StationSerialNumber("ST0001"));
    private static readonly ContainerPlace St2 = ContainerPlace.Station(new StationSerialNumber("ST0002"));
    private static readonly ContainerPlace Aa1 = ContainerPlace.Device(new DeviceSerialNumber("AA0001"));
    private static readonly ContainerPlace Zz1 = ContainerPlace.Device(new DeviceSerialNumber("ZZ0001"));
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 9, 0, 0, TimeSpan.Zero);
    private static readonly CarrierTypeId CarrierX = new("X");

    private static readonly ContainerSetup Setup = new(
        [Blade, Board],
        PlateCarrier.Of(CarrierX),
        [
            new ContainerSite(St1, new PanelId("S1"), [Blade]),
            new ContainerSite(St2, new PanelId("S2"), [Board]),
            new ContainerSite(Aa1, new PanelId("D"), [Blade, Board]),
        ]);

    private static HostContainerTransportRequest ToDevice(PlateTypeId? kind = null) =>
        new(C1, P1, kind ?? Blade, Aa1) { Source = HostContainerSource.At(St1) };

    private static HostContainerTransportFacts Facts(ContainerRecord? record = null, HostContainerCommand? remembered = null, bool inTransport = false, ContainerSetup? setup = null, bool running = true) =>
        new(remembered, record, inTransport, setup ?? Setup, running, Now);

    private static ContainerRecord At(ContainerPlace place, PlateTypeId? kind = null) => new(P1, kind ?? Blade, new ContainerAt(place), Now.AddHours(-1));

    [Fact]
    public void 知らないIDで搬送元を添えた頼みはそこにあるものとして記録を作って運ぶ()
    {
        var decision = Assert.IsType<HostContainerDecision.Carry>(HostContainerTransportRules.Decide(ToDevice(), Facts()));

        Assert.Equal(
            new HostContainerPlan(
                RegisterAtSource: true,
                St1,
                new HostTransferPlace(new PanelId("S1"), "station:ST0001"),
                new HostTransferPlace(new PanelId("D"), "device:AA0001"),
                CarrierX,
                TransportPriority.Unranked,
                Now,
                HostWaitingReason.NotWaiting),
            decision.Plan);
    }

    [Fact]
    public void 知っているIDは記録の所在から運び優先度と必要時刻を添え停止中なら待っている()
    {
        var request = new HostContainerTransportRequest(C1, P1, Blade, Aa1) { Priority = WorkPriority.Rank(2), NeededBy = HostNeededBy.At(Now.AddMinutes(30)) };

        var plan = Assert.IsType<HostContainerDecision.Carry>(HostContainerTransportRules.Decide(request, Facts(At(St1), running: false))).Plan;

        Assert.False(plan.RegisterAtSource);
        Assert.Equal(St1, plan.Source);
        Assert.Equal(TransportPriority.Rank(2), plan.Priority);
        Assert.Equal(Now.AddMinutes(30), plan.NeededBy);
        Assert.Equal(HostWaitingReason.OperationStopped, plan.Waiting);
    }

    [Fact]
    public void 同じコマンドIDで中身が同じなら前の答えを返し違えば断る()
    {
        var remembered = new HostContainerCommand(ToDevice(), St1, new TransportId(1), new HostRequestAccepted(HostWaitingReason.NotWaiting), Now);

        Assert.Equal(new HostContainerDecision.Replay(remembered.Answer), HostContainerTransportRules.Decide(ToDevice(), Facts(remembered: remembered)));
        Assert.Equal(new HostContainerDecision.Refuse(HostRequestRefusal.CommandIdReused), HostContainerTransportRules.Decide(ToDevice(Board), Facts(remembered: remembered)));
    }

    [Theory]
    [MemberData(nameof(Refusals))]
    public void 運ぶのに要る分だけ確かめて合わなければわけを添えて断る(string because, HostContainerTransportRequest request, ContainerRecord? record, bool inTransport, ContainerSetup setup, HostRequestRefusal expected)
    {
        Assert.True(HostContainerTransportRules.Decide(request, Facts(record, inTransport: inTransport, setup: setup)) is HostContainerDecision.Refuse { Reason: var reason } && reason == expected, because);
    }

    public static TheoryData<string, HostContainerTransportRequest, ContainerRecord?, bool, ContainerSetup, HostRequestRefusal> Refusals() => new()
    {
        { "同じ入れ物を運ぶ搬送が、もうある", ToDevice(), At(St1), true, Setup, HostRequestRefusal.AlreadyInTransport },
        { "知らない種類", ToDevice(new PlateTypeId("ZZZ")), null, false, Setup, HostRequestRefusal.UnknownKind },
        { "知らない ID で、搬送元を添えていない", new HostContainerTransportRequest(C1, P1, Blade, Aa1), null, false, Setup, HostRequestRefusal.UnknownWorkWithoutSource },
        { "所在不明", ToDevice(), new ContainerRecord(P1, Blade, new ContainerLost(ContainerLostReason.IdMismatch), Now), false, Setup, HostRequestRefusal.WorkNotTransportable },
        { "AGV の中", ToDevice(), new ContainerRecord(P1, Blade, new ContainerInAgv(new TransportId(3)), Now), false, Setup, HostRequestRefusal.WorkNotTransportable },
        { "種類が記録と違う", ToDevice(Board), At(St1), false, Setup, HostRequestRefusal.KindMismatch },
        { "添えた搬送元が、所在と合わない", ToDevice(), At(St2), false, Setup, HostRequestRefusal.SourceMismatch },
        { "搬送元が登録にない", new HostContainerTransportRequest(C1, P1, Blade, Aa1) { Source = HostContainerSource.At(Zz1) }, null, false, Setup, HostRequestRefusal.SourceNotRegistered },
        { "搬送先が今いるところと同じ", new HostContainerTransportRequest(C1, P1, Blade, St1), At(St1), false, Setup, HostRequestRefusal.DestinationCannotAccept },
        { "搬送先が登録にない", new HostContainerTransportRequest(C1, P1, Blade, Zz1), At(St1), false, Setup, HostRequestRefusal.DestinationNotRegistered },
        { "搬送先がその種類を受けられない", new HostContainerTransportRequest(C1, P1, Blade, St2), At(Aa1), false, Setup, HostRequestRefusal.DestinationCannotAccept },
        { "プレートを運ぶキャリアの種類を決めていない", ToDevice(), At(St1), false, Setup with { Carrier = PlateCarrier.NotSet }, HostRequestRefusal.CarrierNotDecided },
    };
}
