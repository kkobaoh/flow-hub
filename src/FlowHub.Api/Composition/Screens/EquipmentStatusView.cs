using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// 画面へ送る装置とステーションの様子（気をつけること、ストッカー、在庫、装置の中、ステーションにある消耗品）。変わるたびに番号を進める。
/// </summary>
/// <param name="Version">様子の番号。1から始まり、変わるたびに1つ進む。</param>
/// <param name="Varieties">登録してある品種（ID の順）。</param>
internal sealed record EquipmentStatusSnapshot(long Version, IReadOnlyList<DeviceStatusView> Devices, IReadOnlyList<StationStatusView> Stations, IReadOnlyList<string> Varieties)
{
    /// <summary>ストッカーの設定の版（<c>stocker</c>）。画面は、設定を開いたときの版を添えて保存する（docs/domain/system.md「設定を2人が同時に保存したとき」）。</summary>
    public IReadOnlyDictionary<string, string> Revisions { get; init; } = TabRevisions.Empty.Tokens;

    public static EquipmentStatusSnapshot From(long version, ConsumablesStatuses statuses)
    {
        ArgumentNullException.ThrowIfNull(statuses);
        return new EquipmentStatusSnapshot(version, [.. statuses.Devices.Select(DeviceStatusView.From)], [.. statuses.Stations.Select(StationStatusView.From)], [.. statuses.Varieties.Select(v => v.Value)]);
    }

    public static EquipmentStatusSnapshot From(long version, EquipmentScreenState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return From(version, state.Statuses) with { Revisions = state.Revisions.Tokens };
    }
}

/// <summary>画面へ送る、装置とステーションの様子のもと（消耗品の管理の様子と、ストッカーの設定の版）。</summary>
internal sealed record EquipmentScreenState(ConsumablesStatuses Statuses, TabRevisions Revisions);

/// <summary>画面へ送る装置の様子（中身の意味は <see cref="DeviceStatus"/>）。</summary>
/// <param name="StockerSlots">すべてのスロットの中身。空いていれば、消耗品は null。</param>
internal sealed record DeviceStatusView(
    string SerialNumber,
    int Shortage,
    int CollectWaiting,
    IReadOnlyList<SlotView> MismatchedSlots,
    IReadOnlyList<string> SetupErrors,
    IReadOnlyList<StockerLineView> Stocker,
    SlotSummaryView Slots,
    IReadOnlyList<HeldView> Processing,
    IReadOnlyList<StockerSlotView> StockerSlots,
    IReadOnlyList<HeldView> Handover,
    string Panel)
{
    /// <summary>プレートの置き場所ごとの設定（置き場所の番号の順）。</summary>
    public IReadOnlyList<PlatePlaceView> PlatePlaces { get; init; } = [];

    public static DeviceStatusView From(DeviceStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return new DeviceStatusView(
            status.Device.Value,
            status.Shortage,
            status.CollectWaiting,
            [.. status.MismatchedSlots.Select(s => new SlotView(s.Stocker, s.Slot))],
            [.. status.SetupErrors.Select(v => v.Value)],
            [.. status.Stocker.Select(StockerLineView.From)],
            new SlotSummaryView(status.Slots.Total, status.Slots.Free, status.Slots.Delivering),
            [.. status.Processing.Select(HeldView.From)],
            [.. status.StockerSlots.Select(StockerSlotView.From)],
            [.. status.Handover.Select(HeldView.From)],
            status.TransferPanel.Value)
        {
            PlatePlaces = [.. status.PlatePlaces.Select(PlatePlaceView.From)],
        };
    }

    public bool Equals(DeviceStatusView? other) =>
        other is not null
        && SerialNumber == other.SerialNumber
        && Shortage == other.Shortage
        && CollectWaiting == other.CollectWaiting
        && MismatchedSlots.SequenceEqual(other.MismatchedSlots)
        && SetupErrors.SequenceEqual(other.SetupErrors)
        && Stocker.SequenceEqual(other.Stocker)
        && Slots == other.Slots
        && Processing.SequenceEqual(other.Processing)
        && StockerSlots.SequenceEqual(other.StockerSlots)
        && Handover.SequenceEqual(other.Handover)
        && Panel == other.Panel
        && PlatePlaces.SequenceEqual(other.PlatePlaces);

    public override int GetHashCode() => HashCode.Combine(SerialNumber, Shortage, CollectWaiting, Slots);
}

/// <summary>ストッカーのスロット（ストッカーの番号とスロットの番号。どちらも 1 から）。</summary>
internal sealed record SlotView(int Stocker, int Slot);

/// <summary>ストッカーの設定の1行。優先度は、装置ごとの優先度の順位（設定していなければ null）。</summary>
internal sealed record StockerLineView(string Variety, int Target, int Have, int? Priority)
{
    public static StockerLineView From(StockerLine line) => new(
        line.Variety.Value,
        line.Target,
        line.Have,
        line.Priority switch
        {
            RankedDevicePriority ranked => ranked.Rank,
            UnrankedDevicePriority => null,
            _ => throw new ArgumentOutOfRangeException(nameof(line), line.Priority, "知らない優先度です。"),
        });
}

internal sealed record SlotSummaryView(int Total, int Free, int Delivering);

/// <summary>プレートの置き場所1つの設定とプレート。優先度は、装置ごとの優先度の順位（設定していなければ null）。</summary>
internal sealed record PlatePlaceView(int Place, IReadOnlyList<PlaceCountView> Counts, int? Priority)
{
    public PlacePlateView Plate { get; init; } = PlacePlateView.None;

    public static PlatePlaceView From(PlatePlaceLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return new PlatePlaceView(
            line.Place,
            [.. line.Counts.Select(c => new PlaceCountView(c.Variety.Value, c.Count))],
            line.Priority switch
            {
                RankedDevicePriority ranked => ranked.Rank,
                UnrankedDevicePriority => null,
                _ => throw new ArgumentOutOfRangeException(nameof(line), line.Priority, "知らない優先度です。"),
            })
        {
            Plate = PlacePlateView.From(line.Plate),
            NeedsCheck = line.NeedsCheck,
        };
    }

    /// <summary>「確かめてください」か（プレートが所在不明になった。人が確かめて解くまで、プレートを頼まない）。</summary>
    public bool NeedsCheck { get; init; }

    public bool Equals(PlatePlaceView? other) =>
        other is not null && Place == other.Place && Priority == other.Priority && Counts.SequenceEqual(other.Counts) && Plate == other.Plate && NeedsCheck == other.NeedsCheck;

    public override int GetHashCode() => HashCode.Combine(Place, Priority);
}

/// <summary>置き場所の設定の1行。</summary>
internal sealed record PlaceCountView(string Variety, int Count);

/// <summary>置き場所のプレート。</summary>
/// <param name="Kind"><c>none</c>（ない）、<c>requested</c>（ステーションに頼んでいる）、<c>placed</c>（置いてある）。</param>
/// <param name="Request">頼んだプレートの番号（<c>requested</c> のときだけ）。</param>
/// <param name="Station">頼んだステーション（<c>requested</c> のときだけ）。</param>
/// <param name="Stage">頼みの段階（<c>requested</c> のときだけ。<see cref="PlateStageText"/>）。</param>
/// <param name="Consumables">載っている消耗品（<c>placed</c> のときだけ。ほかは空）。</param>
internal sealed record PlacePlateView(string Kind, long? Request, string? StationSerialNumber, string? Stage, IReadOnlyList<HeldView> Consumables)
{
    public static PlacePlateView None { get; } = new("none", null, null, null, []);

    public static PlacePlateView From(PlacePlate plate) => plate switch
    {
        NoPlacePlate => None,
        RequestedPlacePlate requested => new PlacePlateView("requested", requested.Request.Value, requested.Station.Value, PlateStageText.Of(requested.Stage), []),
        PlacedPlacePlate placed => new PlacePlateView("placed", null, null, null, [.. placed.Consumables.Select(HeldView.From)])
        {
            PlateType = placed.PlateType.Value,
            Recovery = PlateRecoveryView.From(placed.Recovery),
        },
        _ => throw new InvalidOperationException($"知らない置き場所のプレートです（{plate}）。"),
    };

    /// <summary>置いてあるプレートの種類（<c>placed</c> のときだけ）。</summary>
    public string? PlateType { get; init; }

    /// <summary>置いてあるプレートの回収の様子（<c>placed</c> のときだけ）。</summary>
    public PlateRecoveryView? Recovery { get; init; }

    public bool Equals(PlacePlateView? other) =>
        other is not null && Kind == other.Kind && Request == other.Request && StationSerialNumber == other.StationSerialNumber && Stage == other.Stage && Consumables.SequenceEqual(other.Consumables)
        && PlateType == other.PlateType && Recovery == other.Recovery;

    public override int GetHashCode() => HashCode.Combine(Kind, Request);
}

/// <summary>置き場所のプレートの回収の様子。</summary>
/// <param name="State"><c>none</c>（回収しない）、<c>decided</c>（回収すると決めた。まだ頼んでいない）、<c>requested</c>（回収の搬送を頼んだ）。</param>
/// <param name="Reason"><c>allDiscarded</c>（すべて廃棄になった）か <c>deviceInstruction</c>（装置の指示）。<c>none</c> のときは null。</param>
/// <param name="Transport">頼んだ搬送の番号（<c>requested</c> のときだけ）。</param>
/// <param name="WaitingForProcessing">加工部に取り込んでいるものが戻るのを待っている（<c>decided</c> のときだけ true になりうる）。</param>
internal sealed record PlateRecoveryView(string State, string? Reason, long? Transport, bool WaitingForProcessing)
{
    public static PlateRecoveryView From(PlateRecoveryStatus status) => status switch
    {
        NoPlateRecovery => new("none", null, null, false),
        PlateRecoveryDecided decided => new("decided", ReasonText(decided.Reason), null, decided.WaitingForProcessing),
        PlateRecoveryRequested requested => new("requested", ReasonText(requested.Reason), requested.Transport.Value, false),
        _ => throw new InvalidOperationException($"知らない回収の様子です（{status}）。"),
    };

    private static string ReasonText(PlateRecoveryReason reason) => reason switch
    {
        PlateRecoveryReason.AllDiscarded => "allDiscarded",
        PlateRecoveryReason.DeviceInstruction => "deviceInstruction",
        _ => throw new InvalidOperationException($"知らない回収のわけです（{reason}）。"),
    };
}

/// <summary>頼んだプレートの段階の文字：<c>requested</c>（応答を待っている）、<c>accepted</c>（作れると応答があった）、<c>made</c>（できた）。</summary>
internal static class PlateStageText
{
    public static string Of(PlateRequestStage stage) => stage switch
    {
        PlateRequestStage.Requested => "requested",
        PlateRequestStage.Accepted => "accepted",
        PlateRequestStage.Made => "made",
        _ => throw new InvalidOperationException($"知らない頼みの段階です（{stage}）。"),
    };
}

/// <summary>スロットと、その中身（空いていれば null）。</summary>
internal sealed record StockerSlotView(int Stocker, int Slot, HeldView? Consumable)
{
    public static StockerSlotView From(StockerSlot slot)
    {
        ArgumentNullException.ThrowIfNull(slot);
        return new StockerSlotView(
            slot.Slot.Stocker,
            slot.Slot.Slot,
            slot.Content switch
            {
                OccupiedSlot occupied => HeldView.From(occupied.Consumable),
                EmptySlot => null,
                _ => throw new InvalidOperationException($"知らないスロットの中身です（{slot.Content}）。"),
            });
    }
}

/// <summary>
/// 装置の中にある消耗品（中身の意味は <see cref="HeldConsumable"/>）。
/// </summary>
/// <param name="Variety">品種。わからなければ null。</param>
/// <param name="Condition"><c>new</c>（新品）か <c>used</c>（中古品）。品種がわからないものは、記録の状態も確かでないので null。</param>
internal sealed record HeldView(string Id, string? Variety, string? Condition, bool Mismatched, bool DiscardRequested, RecoveryView Recovery)
{
    public static HeldView From(HeldConsumable held)
    {
        ArgumentNullException.ThrowIfNull(held);
        return new HeldView(held.Id.Value, (held.Variety as KnownVariety)?.Variety.Value, ConditionText.Of((held.Variety as KnownVariety)?.Variety, held.Condition), held.Mismatched, held.DiscardRequested, RecoveryView.From(held.Recovery));
    }
}

/// <summary>回収の様子。</summary>
/// <param name="State"><c>none</c>（回収しない）、<c>needed</c>（回収が要る。まだ頼んでいない）、<c>requested</c>（回収を頼んだ）。</param>
/// <param name="Reason">回収が要るわけ（<c>needed</c> のときだけ）。<c>mismatch</c>、<c>notInSetting</c>、<c>surplus</c>、<c>discard</c>。</param>
internal sealed record RecoveryView(string State, string? Reason)
{
    public static RecoveryView From(RecoveryState recovery) => recovery switch
    {
        NotRecovering => new RecoveryView("none", null),
        RecoveryNeeded needed => new RecoveryView("needed", ReasonText(needed.Reason)),
        RecoveryRequested => new RecoveryView("requested", null),
        _ => throw new InvalidOperationException($"知らない回収の様子です（{recovery}）。"),
    };

    private static string ReasonText(RecoveryReason reason) => reason switch
    {
        RecoveryReason.Mismatch => "mismatch",
        RecoveryReason.NotInSetting => "notInSetting",
        RecoveryReason.Surplus => "surplus",
        RecoveryReason.Discard => "discard",
        _ => throw new InvalidOperationException($"知らない回収のわけです（{reason}）。"),
    };
}

/// <summary>画面へ送るステーションの様子（中身の意味は <see cref="StationStatus"/>）。</summary>
internal sealed record StationStatusView(string SerialNumber, int NeedsCheck, int ReplenishWaiting, IReadOnlyList<StationLineView> Stock, IReadOnlyList<StationItemView> Items, string Panel)
{
    public static StationStatusView From(StationStatus status)
    {
        ArgumentNullException.ThrowIfNull(status);
        return new StationStatusView(
            status.Station.Value,
            status.NeedsCheck,
            status.ReplenishWaiting,
            [.. status.Stock.Select(l => new StationLineView(l.Variety.Value, l.Available, l.Reserved, l.ReplenishWaiting))],
            [.. status.Items.Select(StationItemView.From)],
            status.TransferPanel.Value)
        {
            EmptyPlates = [.. status.EmptyPlates.Select(e => new PlateTypeCountView(e.PlateType.Value, e.Count))],
            PlateRequests = [.. status.PlateRequests.Select(StationPlateRequestView.From)],
        };
    }

    /// <summary>プレートの種類ごとの空のプレートの枚数。</summary>
    public IReadOnlyList<PlateTypeCountView> EmptyPlates { get; init; } = [];

    /// <summary>このステーションに頼んでいるプレート（頼んだ順）。</summary>
    public IReadOnlyList<StationPlateRequestView> PlateRequests { get; init; } = [];

    public bool Equals(StationStatusView? other) =>
        other is not null
        && SerialNumber == other.SerialNumber
        && NeedsCheck == other.NeedsCheck
        && ReplenishWaiting == other.ReplenishWaiting
        && Stock.SequenceEqual(other.Stock)
        && Items.SequenceEqual(other.Items)
        && Panel == other.Panel
        && EmptyPlates.SequenceEqual(other.EmptyPlates)
        && PlateRequests.SequenceEqual(other.PlateRequests);

    public override int GetHashCode() => HashCode.Combine(SerialNumber, NeedsCheck, ReplenishWaiting);
}

internal sealed record StationLineView(string Variety, int Available, int Reserved, int ReplenishWaiting);

internal sealed record PlateTypeCountView(string PlateType, int Count);

/// <summary>ステーションに頼んでいるプレート（中身の意味は <see cref="StationPlateRequest"/>）。段階は <see cref="PlateStageText"/>。</summary>
internal sealed record StationPlateRequestView(long Request, string DeviceSerialNumber, int Place, IReadOnlyList<PlaceCountView> Contents, string Stage, DateTimeOffset RequestedAt, bool Unanswered)
{
    public static StationPlateRequestView From(StationPlateRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new StationPlateRequestView(
            request.Request.Value,
            request.Device.Value,
            request.Place,
            [.. request.Contents.Select(c => new PlaceCountView(c.Variety.Value, c.Count))],
            PlateStageText.Of(request.Stage),
            request.RequestedAt,
            request.Unanswered);
    }

    public bool Equals(StationPlateRequestView? other) =>
        other is not null && Request == other.Request && DeviceSerialNumber == other.DeviceSerialNumber && Place == other.Place && Contents.SequenceEqual(other.Contents)
        && Stage == other.Stage && RequestedAt == other.RequestedAt && Unanswered == other.Unanswered;

    public override int GetHashCode() => HashCode.Combine(Request, Stage);
}

/// <summary>ステーションにある消耗品。</summary>
/// <param name="Condition"><c>new</c> か <c>used</c>。品種がわからないものは null。</param>
internal sealed record StationItemView(string Id, string? Variety, string? Condition, DateTimeOffset ArrivedAt, StationItemStateView State)
{
    public static StationItemView From(StationItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return new StationItemView(item.Id.Value, (item.Variety as KnownVariety)?.Variety.Value, ConditionText.Of((item.Variety as KnownVariety)?.Variety, item.Condition), item.ArrivedAt, StationItemStateView.From(item.State));
    }
}

/// <summary>
/// ステーションにある消耗品の状態。
/// </summary>
/// <param name="Kind"><c>deliverable</c>、<c>reserved</c>、<c>designated</c>、<c>needsCheck</c>、<c>shipping</c>、<c>notDeliverable</c>。</param>
/// <param name="Device">届ける予約と指名の、届け先の装置。</param>
/// <param name="Reason">要確認のわけ（<c>unregisteredId</c>、<c>foundAfterLost</c>、<c>idMismatch</c>）。</param>
internal sealed record StationItemStateView(string Kind, string? DeviceSerialNumber, string? Reason)
{
    public static StationItemStateView From(StationItemState state) => state switch
    {
        Deliverable => new StationItemStateView("deliverable", null, null),
        ReservedForDelivery reserved => new StationItemStateView("reserved", reserved.Device.Value, null),
        DesignatedFor designated => new StationItemStateView("designated", designated.Device.Value, null),
        CheckNeeded check => new StationItemStateView("needsCheck", null, CheckReasonText.Of(check.Reason)),
        ShippingRequested => new StationItemStateView("shipping", null, null),
        NotDeliverable => new StationItemStateView("notDeliverable", null, null),
        _ => throw new InvalidOperationException($"知らない消耗品の状態です（{state}）。"),
    };
}

/// <summary>新品か中古品かを、画面へ送る文字にする。</summary>
internal static class ConditionText
{
    /// <summary>品種がわからないものは、記録の状態も確かでないので null。</summary>
    public static string? Of(VarietyId? variety, ConsumableCondition condition) =>
        variety is null ? null : Of(condition);

    public static string Of(ConsumableCondition condition) => condition switch
    {
        ConsumableCondition.New => "new",
        ConsumableCondition.Used => "used",
        _ => throw new InvalidOperationException($"知らない消耗品の状態です（{condition}）。"),
    };

    /// <summary>画面から届いた文字を、新品か中古品かにする。知らない文字なら、頼みの形の誤り。</summary>
    public static ConsumableCondition Parse(string? text) => text switch
    {
        "new" => ConsumableCondition.New,
        "used" => ConsumableCondition.Used,
        _ => throw new ArgumentException($"新品か中古品かの指定が正しくありません（{text}）。", nameof(text)),
    };
}
