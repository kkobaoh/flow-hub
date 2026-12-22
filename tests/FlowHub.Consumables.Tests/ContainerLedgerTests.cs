using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Application;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Consumables.Tests;

/// <summary>入れ物の記録の窓口（消耗品のスタンダード）：記録、受け渡しの許可、完了で所在を変えて照合する、取りやめ、手直し、再起動。</summary>
public sealed class ContainerLedgerTests
{
    private const string Requester = "hostlink-consumables";
    private static readonly ContainerId P1 = new("P-1");
    private static readonly ContainerId P2 = new("P-2");
    private static readonly PlateTypeId Blade = new("BLADE");
    private static readonly StationSerialNumber Station = new("ST0001");
    private static readonly DeviceSerialNumber Device = new("AA0001");
    private static readonly ContainerPlace St1 = ContainerPlace.Station(Station);
    private static readonly ContainerPlace Aa1 = ContainerPlace.Device(Device);
    private static readonly TransportId T1 = new(1);

    private static readonly ContainerSetup Setup = new(
        [Blade],
        PlateCarrier.Of(new CarrierTypeId("X")),
        [new ContainerSite(St1, new PanelId("S"), [Blade]), new ContainerSite(Aa1, new PanelId("D"), [Blade])]);

    private readonly FakeTimeProvider _time = new(ConsumablesFixture.Start);
    private readonly MemoryContainerStore _store = new();
    private readonly NoDispatching _dispatching = new();
    private readonly RecordingTransferDesk _desk = new();
    private readonly RecordingPublisher _events = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private ContainerLedger Create() => new(_store, () => Setup, _dispatching, _desk, _events, _time, Requester);

    private TransferPermissionRequested Permission(TransferSide side, ContainerPlace partner, string? cargo = null, string requester = Requester) =>
        new(EventMetadata.CreateRoot("t", _time), T1, requester, [cargo ?? P1.CargoRef], partner.Endpoint, side);

    private TransferReported Reported(TransferSide side, ContainerPlace partner, ContainerId container, string requester = Requester) =>
        new(EventMetadata.CreateRoot("t", _time), T1, requester, partner.Partner, side, new ContainerTransferred(container));

    [Fact]
    public async Task 知らないIDの入れ物をその場所にあるものとして記録して残し同じIDはもう作らない()
    {
        var ledger = Create();

        Assert.Equal(ContainerRegisterResult.Registered, await ledger.RegisterFoundAsync(P1, Blade, St1, Token));
        Assert.Equal(ContainerRegisterResult.AlreadyRecorded, await ledger.RegisterFoundAsync(P1, Blade, Aa1, Token));

        var record = new ContainerRecord(P1, Blade, new ContainerAt(St1), ConsumablesFixture.Start);
        Assert.Equal([record], ledger.Containers());
        Assert.Equal([record], _store.Records);
        Assert.Empty(_events.Published); // 記録を作ったことは、頼みを受けた上位との連携が報告する
        Assert.Equal(Setup, ledger.Setup());
    }

    [Fact]
    public async Task 積む許可は入れ物のIDを添えて自分の要求元で出し同じ頼みが重なっても2回は出さない()
    {
        var ledger = Create();
        await ledger.RegisterFoundAsync(P1, Blade, St1, Token);

        await ledger.OnTransferPermissionRequestedAsync(Permission(TransferSide.Load, St1), Token);
        await ledger.OnTransferPermissionRequestedAsync(Permission(TransferSide.Load, St1), Token);

        var grant = Assert.Single(_desk.All);
        Assert.Equal((Requester, St1.Partner, T1, TransferSide.Load, (TransferContents)new ContainerTransferContents(P1)), grant);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task ほかの要求元の許可の頼みは扱わない()
    {
        var ledger = Create();
        await ledger.RegisterFoundAsync(P1, Blade, St1, Token);

        await ledger.OnTransferPermissionRequestedAsync(Permission(TransferSide.Load, St1, requester: "consumables"), Token);

        Assert.Empty(_desk.All);
        Assert.Empty(_events.Published);
    }

    [Fact]
    public async Task 読めない頼みと入れ物が相手のところにない頼みには許可を出さずわけを知らせる()
    {
        var ledger = Create();
        await ledger.RegisterFoundAsync(P1, Blade, St1, Token);

        await ledger.OnTransferPermissionRequestedAsync(Permission(TransferSide.Load, St1, cargo: "work:1"), Token);
        await ledger.OnTransferPermissionRequestedAsync(Permission(TransferSide.Load, Aa1), Token);
        await ledger.OnTransferPermissionRequestedAsync(Permission(TransferSide.Load, St1, cargo: P2.CargoRef), Token);

        Assert.Empty(_desk.All);
        Assert.Equal(
            [
                (ContainerTransferRefusal.RequestUnreadable, "work:1"),
                (ContainerTransferRefusal.ContainerNotThere, "P-1"),
                (ContainerTransferRefusal.ContainerNotFound, "P-2"),
            ],
            _events.Published.OfType<ContainerTransferNotGranted>().Select(e => (e.Reason, e.Cargo)));
    }

    [Fact]
    public async Task 積んだ完了でAGVの中にし降ろした完了で装置にして残してから配車に伝え所在の変化を知らせる()
    {
        var ledger = Create();
        await ledger.RegisterFoundAsync(P1, Blade, St1, Token);

        await ledger.OnTransferPermissionRequestedAsync(Permission(TransferSide.Load, St1), Token);
        await ledger.OnTransferReportedAsync(Reported(TransferSide.Load, St1, P1), Token);
        Assert.Equal(new ContainerInAgv(T1), Assert.Single(ledger.Containers()).Location);
        Assert.Equal(new ContainerInAgv(T1), Assert.Single(_store.Records).Location);

        await ledger.OnTransferPermissionRequestedAsync(Permission(TransferSide.Unload, Aa1), Token);
        await ledger.OnTransferReportedAsync(Reported(TransferSide.Unload, Aa1, P1), Token);
        await ledger.OnTransferReportedAsync(Reported(TransferSide.Unload, Aa1, P1), Token); // 重なって届いた完了は、何もしない

        Assert.Equal(new ContainerAt(Aa1), Assert.Single(ledger.Containers()).Location);
        Assert.Equal([T1, T1], _dispatching.TransferCompleted);
        Assert.Equal(
            [
                (P1, (ContainerLocation)new ContainerAt(St1), (ContainerLocation)new ContainerInAgv(T1)),
                (P1, new ContainerInAgv(T1), new ContainerAt(Aa1)),
            ],
            _events.Published.OfType<ContainerLocationChanged>().Select(e => (e.Container, e.Before, e.After)));
    }

    [Fact]
    public async Task 許可を出していない完了とほかの要求元の完了は扱わない()
    {
        var ledger = Create();
        await ledger.RegisterFoundAsync(P1, Blade, St1, Token);

        await ledger.OnTransferReportedAsync(Reported(TransferSide.Load, St1, P1), Token);
        await ledger.OnTransferPermissionRequestedAsync(Permission(TransferSide.Load, St1), Token);
        await ledger.OnTransferReportedAsync(Reported(TransferSide.Load, St1, P1, requester: "consumables"), Token);

        Assert.Equal(new ContainerAt(St1), Assert.Single(ledger.Containers()).Location);
        Assert.Empty(_dispatching.TransferCompleted);
    }

    [Fact]
    public async Task 約束と違うIDが届いたら約束した入れ物を所在不明にして配車には完了を伝え照合の結果を知らせる()
    {
        var ledger = Create();
        await ledger.RegisterFoundAsync(P1, Blade, St1, Token);
        await ledger.OnTransferPermissionRequestedAsync(Permission(TransferSide.Load, St1), Token);

        await ledger.OnTransferReportedAsync(Reported(TransferSide.Load, St1, P2), Token);

        Assert.Equal(new ContainerLost(ContainerLostReason.IdMismatch), Assert.Single(ledger.Containers()).Location);
        Assert.Equal([T1], _dispatching.TransferCompleted);
        var mismatch = Assert.Single(_events.Published.OfType<ContainerTransferMismatched>());
        Assert.Equal((T1, P1, P2), (mismatch.Transport, mismatch.Expected, mismatch.Reported));
        Assert.Equal(new ContainerLost(ContainerLostReason.IdMismatch), Assert.Single(_events.Published.OfType<ContainerLocationChanged>()).After);
    }

    [Fact]
    public async Task 受け渡しの途中で取りやめて積んでいたかわからなければ所在不明にしそうでなければそのまま()
    {
        var ledger = Create();
        await ledger.RegisterFoundAsync(P1, Blade, St1, Token);
        await ledger.RegisterFoundAsync(P2, Blade, St1, Token);
        await ledger.OnTransferPermissionRequestedAsync(Permission(TransferSide.Load, St1), Token);

        await ledger.OnTransportCanceledAsync(new TransportCanceled(EventMetadata.CreateRoot("t", _time), T1, "consumables", new Traffic.Contracts.AgvSerialNumber("AG0001"), Loaded: false, CargoLost: true), Token);
        Assert.Equal(new ContainerAt(St1), ledger.Containers()[0].Location); // ほかの要求元の搬送

        await ledger.OnTransportCanceledAsync(new TransportCanceled(EventMetadata.CreateRoot("t", _time), T1, Requester, new Traffic.Contracts.AgvSerialNumber("AG0001"), Loaded: false, CargoLost: true), Token);

        Assert.Equal(new ContainerLost(ContainerLostReason.TransferInterrupted), ledger.Containers()[0].Location);
        Assert.Equal(new ContainerAt(St1), ledger.Containers()[1].Location);
        Assert.Equal(new ContainerLost(ContainerLostReason.TransferInterrupted), Assert.Single(_events.Published.OfType<ContainerLocationChanged>()).After);

        // 取りやめたあとに届いた完了は、扱わない
        await ledger.OnTransferReportedAsync(Reported(TransferSide.Load, St1, P1), Token);
        Assert.Empty(_dispatching.TransferCompleted);
    }

    [Fact]
    public async Task 取り除くと記録から外して消したことを知らせ知らない入れ物は記録にないと答える()
    {
        var ledger = Create();
        await ledger.RegisterFoundAsync(P1, Blade, St1, Token);

        Assert.Equal(ContainerChangeResult.Saved, await ledger.RemoveAsync(P1, Token));
        Assert.Equal(ContainerChangeResult.NotFound, await ledger.RemoveAsync(P1, Token));

        Assert.Empty(ledger.Containers());
        Assert.Empty(_store.Records);
        var removed = Assert.Single(_events.Published.OfType<ContainerRemoved>());
        Assert.Equal((P1, (ContainerLocation)new ContainerAt(St1)), (removed.Container, removed.LastLocation));
    }

    [Fact]
    public async Task 所在を直せるのは所在不明かAGVの中の入れ物だけで登録にない場所へは直さない()
    {
        var ledger = Create();
        await ledger.RegisterFoundAsync(P1, Blade, St1, Token);

        Assert.Equal(ContainerCorrectionResult.NotCorrectable, await ledger.CorrectPlaceAsync(P1, Aa1, Token));
        Assert.Equal(ContainerCorrectionResult.NotFound, await ledger.CorrectPlaceAsync(P2, Aa1, Token));

        await ledger.OnTransferPermissionRequestedAsync(Permission(TransferSide.Load, St1), Token);
        await ledger.OnTransferReportedAsync(Reported(TransferSide.Load, St1, P2), Token); // 所在不明になる
        Assert.Equal(ContainerCorrectionResult.PlaceNotRegistered, await ledger.CorrectPlaceAsync(P1, ContainerPlace.Device(new DeviceSerialNumber("ZZ0001")), Token));
        Assert.Equal(ContainerCorrectionResult.Corrected, await ledger.CorrectPlaceAsync(P1, Aa1, Token));

        Assert.Equal(new ContainerAt(Aa1), Assert.Single(ledger.Containers()).Location);
        Assert.Equal(new ContainerAt(Aa1), Assert.Single(_store.Records).Location);
        Assert.Equal(new ContainerAt(Aa1), _events.Published.OfType<ContainerLocationChanged>().Last().After);
    }

    [Fact]
    public async Task 起動のときAGVの中にあった入れ物を所在不明にして残し直して返す()
    {
        var atStation = new ContainerRecord(P1, Blade, new ContainerAt(St1), ConsumablesFixture.Start);
        var inAgv = new ContainerRecord(P2, Blade, new ContainerInAgv(T1), ConsumablesFixture.Start);
        await _store.SaveAsync(atStation, Token);
        await _store.SaveAsync(inAgv, Token);
        var ledger = Create();

        var lost = await ledger.LoadAsync(Token);

        var after = inAgv with { Location = new ContainerLost(ContainerLostReason.Restarted) };
        Assert.Equal([after], lost);
        Assert.Equal([atStation, after], ledger.Containers());
        Assert.Equal([atStation, after], _store.Records);
    }

    [Fact]
    public async Task 許可を送れなかったら送り直さずにわけを知らせ完了が届けばそのまま扱う()
    {
        var desk = new FailingTransferDesk();
        var ledger = new ContainerLedger(_store, () => Setup, _dispatching, desk, _events, _time, Requester);
        await ledger.RegisterFoundAsync(P1, Blade, St1, Token);

        await ledger.OnTransferPermissionRequestedAsync(Permission(TransferSide.Load, St1), Token);
        var failed = Assert.Single(_events.Published.OfType<ContainerTransferGrantFailed>());
        Assert.Equal((T1, P1, "ST0001"), (failed.Transport, failed.Container, failed.Partner));

        await ledger.OnTransferReportedAsync(Reported(TransferSide.Load, St1, P1), Token);
        Assert.Equal(new ContainerInAgv(T1), Assert.Single(ledger.Containers()).Location);
    }

    /// <summary>メモリーに残す、入れ物の記録の保存先（ID の順に読める）。</summary>
    private sealed class MemoryContainerStore : IContainerStore
    {
        private readonly Dictionary<ContainerId, ContainerRecord> _records = [];

        public IReadOnlyList<ContainerRecord> Records => [.. _records.Values.OrderBy(r => r.Id.Value, StringComparer.Ordinal)];

        public Task<IReadOnlyList<ContainerRecord>> LoadAsync(CancellationToken cancellationToken) => Task.FromResult(Records);

        public Task SaveAsync(ContainerRecord record, CancellationToken cancellationToken)
        {
            _records[record.Id] = record;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(ContainerId container, CancellationToken cancellationToken)
        {
            _records.Remove(container);
            return Task.CompletedTask;
        }
    }

    /// <summary>許可を送れない、受け渡しの窓口。</summary>
    private sealed class FailingTransferDesk : ITransferDesk
    {
        public Task GrantAsync(string requester, TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken) =>
            throw new TimeoutException("つながらない");

        public Task<TransferReportResult> ReportTransferCompletedAsync(TransportId transport, TransferSide side, TransferredItems transferred, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
