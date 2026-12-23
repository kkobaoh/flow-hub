using System.Text.Json;
using System.Text.Json.Serialization;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Infrastructure;

/// <summary>
/// これまでの動きの中身を、DB に置く形（種類の名前と、JSON）にする。読むときは、その逆。
/// 置く形の決まりは、このクラスの中だけに置く。
/// </summary>
internal static class HistoryCodec
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static (string Kind, string Payload) Encode(HistoryChange change)
    {
        ArgumentNullException.ThrowIfNull(change);
        var (kind, payload) = change switch
        {
            Moved moved => ("moved", new Payload { From = PlaceOf(moved.From), To = PlaceOf(moved.To) }),
            ConditionChanged condition => ("conditionChanged", new Payload { FromCondition = condition.From.ToString(), ToCondition = condition.To.ToString() }),
            SlotPlanned planned => ("slotPlanned", new Payload { Device = planned.Device.Value, Stocker = planned.Slot.Stocker, Slot = planned.Slot.Slot }),
            CheckRaised raised => ("checkRaised", new Payload { Reason = raised.Reason.ToString() }),
            CheckResolved => ("checkResolved", new Payload()),
            ManuallyRegistered registered => ("manuallyRegistered", Record(registered.Operator, registered.Variety, registered.Condition, registered.Location)),
            ManuallyEdited edited => ("manuallyEdited", Record(edited.Operator, edited.Variety, edited.Condition, edited.Location)),
            ManuallyDeleted deleted => ("manuallyDeleted", new Payload { Operator = deleted.Operator.Value }),
            CorrectedAtStation corrected => ("correctedAtStation", new Payload { Operator = corrected.Operator.Value, Variety = corrected.Variety.Value, Condition = corrected.Condition.ToString() }),
            Designated designated => ("designated", new Payload { Operator = designated.Operator.Value, Device = designated.Device.Value }),
            DesignationCanceled canceled => ("designationCanceled", new Payload { Operator = canceled.Operator.Value, Device = canceled.Device.Value }),
            ShipmentRequested shipment => ("shipmentRequested", new Payload { Operator = shipment.Operator.Value }),
            ShipmentCanceled canceled => ("shipmentCanceled", new Payload { Operator = canceled.Operator.Value }),
            _ => throw new ArgumentOutOfRangeException(nameof(change), change, "知らないこれまでの動きです。"),
        };
        return (kind, JsonSerializer.Serialize(payload, Options));
    }

    /// <summary>所在を、DB に置く形（JSON）にする（消耗品の記録に使う。これまでの動きと同じ形）。</summary>
    public static string EncodeLocation(ConsumableLocation location)
    {
        ArgumentNullException.ThrowIfNull(location);
        return JsonSerializer.Serialize(LocationOf(location), Options);
    }

    /// <summary>DB に置いた形（JSON）から、所在を読む。</summary>
    public static ConsumableLocation DecodeLocation(string json) =>
        LocationFrom(JsonSerializer.Deserialize<PlacePayload>(json, Options) ?? throw new InvalidOperationException("所在が空です。"));

    public static HistoryChange Decode(string kind, string payload)
    {
        var p = JsonSerializer.Deserialize<Payload>(payload, Options) ?? throw new InvalidOperationException("これまでの動きの中身が空です。");
        return kind switch
        {
            "moved" => new Moved(PlaceFrom(p.From), PlaceFrom(p.To)),
            "conditionChanged" => new ConditionChanged(Parse<ConsumableCondition>(p.FromCondition), Parse<ConsumableCondition>(p.ToCondition)),
            "slotPlanned" => new SlotPlanned(new DeviceSerialNumber(Required(p.Device)), new SlotRef(Required(p.Stocker), Required(p.Slot))),
            "checkRaised" => new CheckRaised(Parse<NeedsCheckReason>(p.Reason)),
            "checkResolved" => new CheckResolved(),
            "manuallyRegistered" => new ManuallyRegistered(OperatorOf(p), new VarietyId(Required(p.Variety)), Parse<ConsumableCondition>(p.Condition), LocationFrom(p.Location)),
            "manuallyEdited" => new ManuallyEdited(OperatorOf(p), new VarietyId(Required(p.Variety)), Parse<ConsumableCondition>(p.Condition), LocationFrom(p.Location)),
            "manuallyDeleted" => new ManuallyDeleted(OperatorOf(p)),
            "correctedAtStation" => new CorrectedAtStation(OperatorOf(p), new VarietyId(Required(p.Variety)), Parse<ConsumableCondition>(p.Condition)),
            "designated" => new Designated(OperatorOf(p), new DeviceSerialNumber(Required(p.Device))),
            "designationCanceled" => new DesignationCanceled(OperatorOf(p), new DeviceSerialNumber(Required(p.Device))),
            "shipmentRequested" => new ShipmentRequested(OperatorOf(p)),
            "shipmentCanceled" => new ShipmentCanceled(OperatorOf(p)),
            _ => throw new InvalidOperationException($"知らないこれまでの動きの種類です（{kind}）。"),
        };
    }

    private static Payload Record(OperatorName by, VarietyId variety, ConsumableCondition condition, ConsumableLocation location) =>
        new() { Operator = by.Value, Variety = variety.Value, Condition = condition.ToString(), Location = LocationOf(location) };

    private static PlacePayload PlaceOf(HistoryPlace place) => place switch
    {
        OutsideSystem => new PlacePayload { Kind = "outside" },
        DiscardedFrom discarded => new PlacePayload { Kind = "discarded", Station = discarded.Station.Value },
        InSystem inSystem => LocationOf(inSystem.Location),
        _ => throw new ArgumentOutOfRangeException(nameof(place), place, "知らない所在です。"),
    };

    private static HistoryPlace PlaceFrom(PlacePayload? place) => Required(place).Kind switch
    {
        "outside" => new OutsideSystem(),
        "discarded" => new DiscardedFrom(new StationSerialNumber(Required(Required(place).Station))),
        _ => new InSystem(LocationFrom(place)),
    };

    private static PlacePayload LocationOf(ConsumableLocation location) => location switch
    {
        AtStation at => new PlacePayload { Kind = "station", Station = at.Station.Value },
        OnAgv onAgv => new PlacePayload { Kind = "agv", Transport = onAgv.Transport.Value },
        AtTransferUnit unit => new PlacePayload { Kind = "handover", Device = unit.Device.Value, Stocker = (unit.PlannedSlot as KnownSlot)?.Slot.Stocker, Slot = (unit.PlannedSlot as KnownSlot)?.Slot.Slot },
        InStocker stocker => new PlacePayload { Kind = "slot", Device = stocker.Device.Value, Stocker = stocker.Slot.Stocker, Slot = stocker.Slot.Slot },
        OnPlate plate => new PlacePayload { Kind = "plate", Device = plate.Device.Value, Place = plate.Place },
        InProcessing processing => new PlacePayload
        {
            Kind = "processing",
            Device = processing.Device.Value,
            Stocker = (processing.Home as ProcessingHome.HomeSlot)?.Slot.Stocker,
            Slot = (processing.Home as ProcessingHome.HomeSlot)?.Slot.Slot,
            Place = (processing.Home as ProcessingHome.HomePlace)?.Place,
        },
        LostInSlot lost => new PlacePayload { Kind = "unknown", Device = lost.Device.Value, Stocker = lost.Slot.Stocker, Slot = lost.Slot.Slot },
        LostLocation => new PlacePayload { Kind = "unknown" },
        _ => throw new ArgumentOutOfRangeException(nameof(location), location, "知らない所在です。"),
    };

    private static ConsumableLocation LocationFrom(PlacePayload? place)
    {
        var p = Required(place);
        SlotRef? slot = p.Stocker is { } stocker && p.Slot is { } number ? new SlotRef(stocker, number) : null;
        DeviceSerialNumber? device = p.Device is { } id ? new DeviceSerialNumber(id) : null;
        return p.Kind switch
        {
            "station" => new AtStation(new StationSerialNumber(Required(p.Station))),
            "agv" => new OnAgv(new TransportId(Required(p.Transport))),
            "handover" => new AtTransferUnit(Required(device), slot is null ? SlotHint.None : SlotHint.At(slot)),
            "slot" => new InStocker(Required(device), Required(slot)),
            "plate" => new OnPlate(Required(device), p.Place ?? throw new InvalidOperationException("置き場所の番号がありません。")),
            "processing" => new InProcessing(
                Required(device),
                slot is not null ? ProcessingHome.AtSlot(slot) : p.Place is { } homePlace ? ProcessingHome.AtPlace(homePlace) : ProcessingHome.Unknown),
            "unknown" => device is not null && slot is not null ? new LostInSlot(device, slot) : new LostLocation(),
            _ => throw new InvalidOperationException($"知らない所在の種類です（{p.Kind}）。"),
        };
    }

    private static OperatorName OperatorOf(Payload p) => new(Required(p.Operator));

    private static T Parse<T>(string? text)
        where T : struct, Enum =>
        Enum.Parse<T>(Required(text));

    private static T Required<T>(T? value)
        where T : class =>
        value ?? throw new InvalidOperationException("これまでの動きの中身が欠けています。");

    private static T Required<T>(T? value)
        where T : struct =>
        value ?? throw new InvalidOperationException("これまでの動きの中身が欠けています。");

    private sealed class Payload
    {
        public string? Operator { get; set; }

        public string? Variety { get; set; }

        public string? Condition { get; set; }

        public string? FromCondition { get; set; }

        public string? ToCondition { get; set; }

        public string? Device { get; set; }

        public int? Stocker { get; set; }

        public int? Slot { get; set; }

        public string? Reason { get; set; }

        public PlacePayload? From { get; set; }

        public PlacePayload? To { get; set; }

        public PlacePayload? Location { get; set; }
    }

    private sealed class PlacePayload
    {
        public string Kind { get; set; } = string.Empty;

        public string? Station { get; set; }

        public long? Transport { get; set; }

        public string? Device { get; set; }

        public int? Stocker { get; set; }

        public int? Slot { get; set; }

        /// <summary>プレートの置き場所の番号。</summary>
        public int? Place { get; set; }
    }
}
