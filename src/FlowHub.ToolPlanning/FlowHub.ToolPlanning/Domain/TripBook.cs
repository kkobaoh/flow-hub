using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Domain;

/// <summary>AGV に積んだままのものの行き先（装置へ届けるか、ステーションへ返すか）。</summary>
internal abstract record CarriedDestination
{
    private CarriedDestination()
    {
    }

    /// <summary>返すとき（いつも、すべて降ろす）。</summary>
    public static CarriedDestination Return { get; } = new ReturnToStation();

    /// <summary>装置へ届ける。</summary>
    /// <param name="CargoRemains">降ろしたあとも、まだ積んだままか（一部だけ届けるとき）。</param>
    public sealed record Deliver(DeviceSerialNumber Device, bool CargoRemains) : CarriedDestination;

    /// <summary>ステーションへ返す。</summary>
    public sealed record ReturnToStation : CarriedDestination
    {
        internal ReturnToStation()
        {
        }
    }
}

/// <summary>
/// AGV 自身を搬送元にした要求。
/// </summary>
/// <param name="LoadedBy">そのものを積んだ、取りやめた搬送（AGV を指す）。</param>
internal sealed record CarriedTrip(TransportId LoadedBy, IReadOnlyList<ConsumableId> Cargo, CarriedDestination Destination)
{
    /// <summary>降ろしたあとも、まだ積んだままか（一部だけ届けるとき）。返すときは、いつもすべて降ろす。</summary>
    public bool CargoRemains => Destination is CarriedDestination.Deliver { CargoRemains: true };

    /// <summary>搬送の目的。</summary>
    public TransportPurpose Purpose => Destination switch
    {
        CarriedDestination.Deliver => TransportPurpose.DeliveryFromAgv,
        CarriedDestination.ReturnToStation => TransportPurpose.ReturnFromAgv,
        _ => throw new InvalidOperationException($"知らない行き先です（{Destination}）。"),
    };
}

/// <summary>出した搬送の要求の中身（プレートを届ける搬送を除く）。</summary>
internal sealed record TripSummary(TransportId Transport, TransportPurpose Purpose, TransportMethod Method, IReadOnlyList<ConsumableId> Cargo)
{
    /// <summary>プレートごと運ぶなら、そのプレート。</summary>
    public TransportPlate Plate { get; init; } = TransportPlate.None;
}

/// <summary>装置の置き場所のプレートを回収する搬送。</summary>
/// <param name="Cargo">頼んだときに載っていた消耗品。</param>
internal sealed record PlateRecoveryTrip(DeviceSerialNumber Device, int Place, PlateTypeId PlateType, IReadOnlyList<ConsumableId> Cargo);

/// <summary>搬送を取りやめたときの後始末。</summary>
/// <param name="Released">予約を解く消耗品。</param>
/// <param name="PlateToRedeliver">積む前に取りやめた、また届けるプレート。なければ null。</param>
/// <param name="PlateRecoveryToRetry">積む前に取りやめた、また回収を頼むプレート。なければ null。</param>
internal sealed record TripCancellation(IReadOnlyList<ConsumableId> Released, PlateRequestId? PlateToRedeliver, PlateRecoveryTrip? PlateRecoveryToRetry);

/// <summary>
/// 出した搬送の要求の台帳（docs/domain/consumables.md「頼んだ搬送の中身」）。まだ完了していない要求（届ける・回収する、プレートを届ける、AGV 自身を搬送元にしたもの）と、
/// 積み込んだあとに取りやめて、ものを AGV に積んだまま止まっている搬送を持つ。
/// </summary>
internal sealed class TripBook
{
    /// <summary>出した要求のうち、まだ完了していないもの。</summary>
    private readonly Dictionary<TransportId, Trip> _requests = [];

    /// <summary>頼んだプレートを届ける搬送（搬送ごとの、頼んだプレートの番号）。</summary>
    private readonly Dictionary<TransportId, PlateRequestId> _plateTrips = [];

    /// <summary>装置の置き場所のプレートを回収する搬送。</summary>
    private readonly Dictionary<TransportId, PlateRecoveryTrip> _plateRecoveries = [];

    /// <summary>積み込んだあとに取りやめて、ものを AGV に積んだまま止まっている搬送（AGV は配車が知っている）。</summary>
    private readonly HashSet<TransportId> _held = [];

    /// <summary>出した、AGV 自身を搬送元にした要求（届けるか返すか）のうち、まだ完了していないもの。</summary>
    private readonly Dictionary<TransportId, CarriedTrip> _carriedTrips = [];

    // ---- 読む ----

    /// <summary>届ける・回収する要求（搬送の番号の順）。</summary>
    public IReadOnlyList<(TransportId Transport, Trip Trip)> Requests => [.. _requests.OrderBy(pair => pair.Key.Value).Select(pair => (pair.Key, pair.Value))];

    /// <summary>AGV 自身を搬送元にした要求（搬送の番号の順）。</summary>
    public IReadOnlyList<(TransportId Transport, CarriedTrip Trip)> CarriedTrips => [.. _carriedTrips.OrderBy(pair => pair.Key.Value).Select(pair => (pair.Key, pair.Value))];

    /// <summary>ものを積んだまま止まっている搬送（搬送の番号の順）。</summary>
    public IReadOnlyList<TransportId> Held => [.. _held.OrderBy(id => id.Value)];

    /// <summary>プレートを届ける搬送と、頼んだプレートの番号。</summary>
    public IReadOnlyList<(TransportId Transport, PlateRequestId Plate)> PlateTrips => [.. _plateTrips.Select(pair => (pair.Key, pair.Value))];

    /// <summary>その搬送で積んだものに、まだ完了していない要求（AGV 自身を搬送元にしたもの）があるか。</summary>
    public bool HasCarriedTripFor(TransportId loadedBy) => _carriedTrips.Values.Any(trip => trip.LoadedBy == loadedBy);

    /// <summary>その搬送を、頼んだ搬送として覚えているか（届ける・回収する要求、プレートの搬送、AGV 自身を搬送元にした要求のどれか）。</summary>
    public bool Knows(TransportId transport) =>
        _requests.ContainsKey(transport) || _plateTrips.ContainsKey(transport) || _plateRecoveries.ContainsKey(transport) || _carriedTrips.ContainsKey(transport);

    /// <summary>その消耗品が入っている、届ける・回収する要求。なければ null。</summary>
    public (TransportId Transport, Trip Trip)? RequestContaining(ConsumableId id) =>
        _requests.FirstOrDefault(pair => pair.Value.Cargo.Contains(id)) is { Value: not null } found ? (found.Key, found.Value) : null;

    /// <summary>その置き場所のプレートを回収する搬送。なければ null。</summary>
    public (TransportId Transport, PlateRecoveryTrip Trip)? PlateRecoveryAt(DeviceSerialNumber device, int place) =>
        FindPlateRecovery(trip => trip.Device == device && trip.Place == place);

    /// <summary>その消耗品の載ったプレートを回収する搬送。なければ null。</summary>
    public (TransportId Transport, PlateRecoveryTrip Trip)? PlateRecoveryContaining(ConsumableId id) =>
        FindPlateRecovery(trip => trip.Cargo.Contains(id));

    private (TransportId Transport, PlateRecoveryTrip Trip)? FindPlateRecovery(Func<PlateRecoveryTrip, bool> matches) =>
        _plateRecoveries.FirstOrDefault(pair => matches(pair.Value)) is { Value: not null } found ? (found.Key, found.Value) : null;

    /// <summary>
    /// 出した要求の中身（画面の搬送の一覧に出す）。届ける・回収する要求と、AGV 自身を搬送元にした要求（1回きりのカンバン）。
    /// </summary>
    public IReadOnlyList<TripSummary> Summaries() =>
    [
        .. _requests.Select(pair => new TripSummary(pair.Key, pair.Value.Kind == TripKind.Delivery ? TransportPurpose.Delivery : TransportPurpose.Recovery, pair.Value.Method, pair.Value.Cargo)),
        .. _carriedTrips.Select(pair => new TripSummary(pair.Key, pair.Value.Purpose, TransportMethod.OneTimeKanban, pair.Value.Cargo)),
        .. _plateRecoveries.Select(pair => new TripSummary(pair.Key, TransportPurpose.Recovery, TransportMethod.Kanban, pair.Value.Cargo)
        {
            Plate = new PlateAtPlace(pair.Value.PlateType, pair.Value.Device, pair.Value.Place),
        }),
    ];

    // ---- 要求を出した・取りやめた（割り当て前） ----

    public void NoteRequested(TransportId transport, Trip trip) => _requests[transport] = trip;

    public void NoteRequested(TransportId transport, CarriedTrip trip) => _carriedTrips[transport] = trip;

    public void NotePlateRequested(TransportId transport, PlateRequestId plate) => _plateTrips[transport] = plate;

    public void NoteRequested(TransportId transport, PlateRecoveryTrip trip) => _plateRecoveries[transport] = trip;

    /// <summary>割り当て前の、届ける・回収する要求を取りやめた。</summary>
    public void ForgetRequest(TransportId transport) => _requests.Remove(transport);

    /// <summary>割り当て前の、AGV 自身を搬送元にした要求を取りやめた。</summary>
    public void ForgetCarriedTrip(TransportId transport) => _carriedTrips.Remove(transport);

    /// <summary>割り当て前の、プレートを届ける搬送を取りやめた。</summary>
    public void ForgetPlateTrip(TransportId transport) => _plateTrips.Remove(transport);

    /// <summary>割り当て前の、プレートを回収する搬送を取りやめた。</summary>
    public void ForgetPlateRecovery(TransportId transport) => _plateRecoveries.Remove(transport);

    /// <summary>積んだまま止まっていた搬送のものが、もうない（届けたか、返したか、記録から消えた）。</summary>
    public void ReleaseHeld(TransportId loadedBy) => _held.Remove(loadedBy);

    // ---- 配車からの知らせ ----

    /// <summary>
    /// 割り当てたあとの搬送を取りやめた。要求を消し、予約を解く消耗品を返す。プレートを積む前に取りやめたら、また届ける。
    /// ものを積んだまま止まったなら、その搬送を覚える（AGV 自身を搬送元にした要求なら、ものは最初に積んだ搬送のまま）。
    /// </summary>
    /// <param name="loaded">ものを積んだまま止まったか。</param>
    public TripCancellation Cancel(TransportId transport, bool loaded)
    {
        var released = new List<ConsumableId>();
        if (_requests.Remove(transport, out var trip))
        {
            released.AddRange(trip.Cargo);
        }

        var plate = _plateTrips.Remove(transport, out var found) && !loaded ? found : null;
        var recovery = _plateRecoveries.Remove(transport, out var collecting) && !loaded ? collecting : null;

        var loadedBy = transport;
        if (_carriedTrips.Remove(transport, out var carried))
        {
            released.AddRange(carried.Cargo);
            loadedBy = carried.LoadedBy;
        }

        if (loaded)
        {
            _held.Add(loadedBy);
        }

        return new TripCancellation(released, plate, recovery);
    }

    /// <summary>
    /// 搬送が完了した。要求を消す。AGV 自身を搬送元にした要求で、全部を届けたか返したなら、積んだまま止まっている搬送からも外す。
    /// </summary>
    public void Complete(TransportId transport)
    {
        _requests.Remove(transport);
        _plateTrips.Remove(transport);
        _plateRecoveries.Remove(transport);
        if (_carriedTrips.Remove(transport, out var carried) && !carried.CargoRemains)
        {
            _held.Remove(carried.LoadedBy);
        }
    }
}
