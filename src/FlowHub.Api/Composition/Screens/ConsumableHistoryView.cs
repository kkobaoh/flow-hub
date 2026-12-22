using FlowHub.Consumables.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// 画面へ送る、消耗品のこれまでの動きの1ページ（新しい順）。
/// </summary>
/// <param name="HasMore">これより古い記録が、まだあるか（「もっと見る」を出す）。</param>
internal sealed record ConsumableHistoryView(IReadOnlyList<HistoryEntryView> Entries, bool HasMore)
{
    /// <summary>画面の1回の読み込みで出す件数。</summary>
    public const int PageSize = 50;

    public static ConsumableHistoryView From(ConsumableHistoryPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        return new ConsumableHistoryView([.. page.Entries.Select(HistoryEntryView.Of)], page.HasMore);
    }
}

/// <summary>
/// これまでの動きの1件。使わない項目は null。
/// </summary>
/// <param name="At">起きた日時（ISO 8601）。</param>
/// <param name="Category">種類。<c>location</c>、<c>manualEntry</c>、<c>condition</c>、<c>designation</c>、<c>plannedSlot</c>、<c>check</c>、<c>shipment</c>。</param>
/// <param name="Kind">
/// 何が起きたか。<c>moved</c>、<c>conditionChanged</c>、<c>slotPlanned</c>、<c>checkRaised</c>、<c>checkResolved</c>、<c>registered</c>、<c>edited</c>、<c>deleted</c>、
/// <c>corrected</c>、<c>designated</c>、<c>designationCanceled</c>、<c>shipmentRequested</c>。
/// </param>
/// <param name="Operator">操作した利用者（ログイン名）。</param>
/// <param name="From">動く前の所在（<c>moved</c>）。</param>
/// <param name="To">動いたあとの所在（<c>moved</c>）。</param>
/// <param name="Location">登録・修正した所在（<c>registered</c>、<c>edited</c>）。</param>
/// <param name="Condition">新品か中古品か（<c>new</c>、<c>used</c>）。<c>conditionChanged</c> では、変わったあと。</param>
/// <param name="FromCondition">変わる前の新品か中古品か（<c>conditionChanged</c>）。</param>
/// <param name="Device">装置（<c>slotPlanned</c>、指名）。</param>
/// <param name="Reason">要確認のわけ（<c>checkRaised</c>）。</param>
internal sealed record HistoryEntryView(
    string At,
    string Category,
    string Kind,
    string? Operator = null,
    HistoryPlaceView? From = null,
    HistoryPlaceView? To = null,
    HistoryPlaceView? Location = null,
    string? Variety = null,
    string? Condition = null,
    string? FromCondition = null,
    string? DeviceSerialNumber = null,
    int? Stocker = null,
    int? Slot = null,
    string? Reason = null)
{
    public static HistoryEntryView Of(ConsumableHistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var at = entry.At.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
        var category = CategoryText(entry.Change.Category);
        return entry.Change switch
        {
            Moved moved => new(at, category, "moved", From: HistoryPlaceView.Of(moved.From), To: HistoryPlaceView.Of(moved.To)),
            ConditionChanged changed => new(at, category, "conditionChanged", Condition: Text(changed.To), FromCondition: Text(changed.From)),
            SlotPlanned planned => new(at, category, "slotPlanned", DeviceSerialNumber: planned.Device.Value, Stocker: planned.Slot.Stocker, Slot: planned.Slot.Slot),
            CheckRaised raised => new(at, category, "checkRaised", Reason: CheckReasonText.Of(raised.Reason)),
            CheckResolved => new(at, category, "checkResolved"),
            ManuallyRegistered registered => new(at, category, "registered", registered.Operator.Value, Location: HistoryPlaceView.Of(registered.Location), Variety: registered.Variety.Value, Condition: Text(registered.Condition)),
            ManuallyEdited edited => new(at, category, "edited", edited.Operator.Value, Location: HistoryPlaceView.Of(edited.Location), Variety: edited.Variety.Value, Condition: Text(edited.Condition)),
            ManuallyDeleted deleted => new(at, category, "deleted", deleted.Operator.Value),
            CorrectedAtStation corrected => new(at, category, "corrected", corrected.Operator.Value, Variety: corrected.Variety.Value, Condition: Text(corrected.Condition)),
            Designated designated => new(at, category, "designated", designated.Operator.Value, DeviceSerialNumber: designated.Device.Value),
            DesignationCanceled canceled => new(at, category, "designationCanceled", canceled.Operator.Value, DeviceSerialNumber: canceled.Device.Value),
            ShipmentRequested shipment => new(at, category, "shipmentRequested", shipment.Operator.Value),
            _ => throw new ArgumentOutOfRangeException(nameof(entry), entry.Change, "知らないこれまでの動きです。"),
        };
    }

    private static string Text(ConsumableCondition condition) => condition switch
    {
        ConsumableCondition.New => "new",
        ConsumableCondition.Used => "used",
        _ => throw new ArgumentOutOfRangeException(nameof(condition), condition, "知らない新品・中古品です。"),
    };

    private static string CategoryText(HistoryCategory category) => category switch
    {
        HistoryCategory.Location => "location",
        HistoryCategory.ManualEntry => "manualEntry",
        HistoryCategory.Condition => "condition",
        HistoryCategory.Designation => "designation",
        HistoryCategory.PlannedSlot => "plannedSlot",
        HistoryCategory.Check => "check",
        HistoryCategory.Shipment => "shipment",
        _ => throw new ArgumentOutOfRangeException(nameof(category), category, "知らないこれまでの動きの種類です。"),
    };
}

/// <summary>
/// これまでの動きの所在。AGV の中は、積んだ搬送の番号で表す（あとから AGV はわからないため）。
/// </summary>
/// <param name="Kind"><c>outside</c>（システムの外）、<c>discarded</c>（廃棄した）、<c>station</c>、<c>slot</c>、<c>processing</c>、<c>handover</c>、<c>agv</c>、<c>unknown</c>。</param>
/// <param name="Stocker">ストッカーの番号（スロット、受け渡し部の入れ先、加工部の元のスロット、所在不明の現物のスロット）。</param>
internal sealed record HistoryPlaceView(string Kind, string? StationSerialNumber = null, string? DeviceSerialNumber = null, int? Stocker = null, int? Slot = null, long? Transport = null)
{
    /// <summary>プレートの置き場所の番号（置き場所のプレートの上にあったときだけ）。</summary>
    public int? Place { get; init; }

    public static HistoryPlaceView Of(HistoryPlace place) => place switch
    {
        OutsideSystem => new("outside"),
        DiscardedFrom discarded => new("discarded", StationSerialNumber: discarded.Station.Value),
        InSystem inSystem => Of(inSystem.Location),
        _ => throw new ArgumentOutOfRangeException(nameof(place), place, "知らない所在です。"),
    };

    public static HistoryPlaceView Of(ConsumableLocation location) => location switch
    {
        AtStation at => new("station", StationSerialNumber: at.Station.Value),
        InStocker stocker => new("slot", DeviceSerialNumber: stocker.Device.Value, Stocker: stocker.Slot.Stocker, Slot: stocker.Slot.Slot),
        OnPlate plate => new("plate", DeviceSerialNumber: plate.Device.Value) { Place = plate.Place },
        InProcessing processing => new(
            "processing", DeviceSerialNumber: processing.Device.Value, Stocker: (processing.Home as ProcessingHome.HomeSlot)?.Slot.Stocker, Slot: (processing.Home as ProcessingHome.HomeSlot)?.Slot.Slot)
        {
            Place = (processing.Home as ProcessingHome.HomePlace)?.Place,
        },
        AtTransferUnit unit => new("handover", DeviceSerialNumber: unit.Device.Value, Stocker: (unit.PlannedSlot as KnownSlot)?.Slot.Stocker, Slot: (unit.PlannedSlot as KnownSlot)?.Slot.Slot),
        OnAgv onAgv => new("agv", Transport: onAgv.Transport.Value),
        LostInSlot lost => new("unknown", DeviceSerialNumber: lost.Device.Value, Stocker: lost.Slot.Stocker, Slot: lost.Slot.Slot),
        LostLocation => new("unknown"),
        _ => throw new ArgumentOutOfRangeException(nameof(location), location, "知らない所在です。"),
    };
}
