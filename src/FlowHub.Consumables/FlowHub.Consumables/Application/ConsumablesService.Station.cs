using FlowHub.Consumables.Domain;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// ステーションまわり（ID の読み取りによる入庫、要確認の修正、出庫）。
/// ステーションは ID しか読めないので、品種は前もって登録された ID と品種の対応から決める。
/// </summary>
public sealed partial class ConsumablesService
{
    /// <summary>
    /// 入庫する予定の消耗品の ID と品種の対応を、前もって登録する（上位システムか人が行う）。
    /// </summary>
    public void RegisterExpectedArrival(ConsumableId id, VarietyId variety) =>
        Locked(() =>
        {
            VarietyKind(variety);
            if (_ledger.Contains(id))
            {
                throw new InvalidOperationException($"消耗品 {id} はすでに登録されています。");
            }

            _replenishment.Expect(id, variety);
            _persistence.AddExpectedArrival(id, variety);
        });

    /// <summary>
    /// ステーションが、入ってきた消耗品の ID を読み取った。
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item>前もって品種の対応が登録されていれば、その品種の新品として入庫する。その品種の、補充を頼んでまだ入庫されていない数を減らす。</item>
    /// <item>未登録で対応もなければ、品種のわからない要確認の消耗品として登録する。</item>
    /// <item>記録上所在不明なら、所在を確定させて要確認にする。</item>
    /// <item>記録上ほかの場所にあれば、通知を正としてステーションに置き、予約を解いて食い違いとして返す。</item>
    /// </list>
    /// </remarks>
    public async Task<NotificationReport> ReportReadAtStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken)
    {
        var report = await LockedAsync(() =>
        {
            Station(station);
            var location = new AtStation(station);
            if (!_ledger.TryFind(id, out var consumable))
            {
                RegisterArrival(id, location);
                return new NotificationReport([]);
            }

            if (consumable.Location == location)
            {
                return new NotificationReport([]); // 同じ読み取りがもう一度届いた
            }

            var lost = consumable.Location is UnknownLocation;
            var check = consumable.NeedsCheck ? consumable.Check
                : lost ? NeedsCheckReason.FoundAfterLost
                : Unhandled(station, consumable.Kind) ? NeedsCheckReason.UnhandledKind
                : NeedsCheckReason.NotNeeded;
            Put(consumable with { Location = location, Check = check });
            NoteArrival(id, location);
            _ledger.ReleaseAll(id);
            return new NotificationReport(lost ? [] : [id]);
        }, cancellationToken).ConfigureAwait(false);

        await PublishStockChangedAsync($"station:{station}", cancellationToken).ConfigureAwait(false);
        await PublishMismatchAsync(station, StationReportKind.Read, report, cancellationToken).ConfigureAwait(false);
        return report;
    }

    /// <summary>
    /// 人がステーションで確かめて、要確認の消耗品の品種と、新品か中古品かを直した。要確認を外す。
    /// 未登録の ID として入庫した消耗品を新品と直したときは、品種の対応なしに届いた補充とみなし、入庫に数える。
    /// </summary>
    /// <returns>直したか。ステーションにある要確認の消耗品でなければ（ほかの人が直した、出庫したなど）、何も変えずに断る。</returns>
    public async Task<CorrectionResult> CorrectAtStationAsync(
        ConsumableId id, VarietyId variety, ConsumableCondition condition, OperatorName by, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(by);
        var station = await LockedAsync(() =>
        {
            var kind = VarietyKind(variety);
            if (!_ledger.TryFind(id, out var consumable) || consumable.Location is not AtStation at || !consumable.NeedsCheck)
            {
                return (StationSerialNumber?)null;
            }

            _ledger.Put(consumable with
            {
                Variety = variety,
                Kind = kind,
                Condition = condition,
                Check = NeedsCheckReason.NotNeeded,
            });
            Record(id, [new CorrectedAtStation(by, variety, condition), .. HistoryChanges.CheckChanges(consumable.Check, NeedsCheckReason.NotNeeded)]);
            if (_replenishment.ForgetArrivedUnregistered(id) && condition == ConsumableCondition.New)
            {
                _replenishment.NoteReplenished(variety);
            }

            return at.Station;
        }, cancellationToken).ConfigureAwait(false);

        if (station is null)
        {
            return CorrectionResult.NotNeedingCheck;
        }

        await PublishStockChangedAsync($"station:{station}", cancellationToken).ConfigureAwait(false);
        return CorrectionResult.Corrected;
    }

    /// <summary>
    /// ステーションに、消耗品の出庫を頼む（上位システムの指示）。出るまで、届ける候補にしない。
    /// 届ける予約が付いているかどうかは、搬送の要求を持つ搬送計画が確かめてから呼ぶ。
    /// </summary>
    /// <returns>頼んだか。ステーションにない消耗品（登録されていないものも）なら、頼まずに断る。</returns>
    public Task<ShipmentResult> RequestShipmentAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken) =>
        SendingAsync(outbox => RequestShipmentAsync(id, by, outbox, cancellationToken), cancellationToken);

    /// <inheritdoc cref="RequestShipmentAsync(ConsumableId, OperatorName, CancellationToken)"/>
    /// <param name="outbox">頼む通信をためる先（呼び出す側が、ロックを外してから送る）。</param>
    public async Task<ShipmentResult> RequestShipmentAsync(ConsumableId id, OperatorName by, OutboundCalls outbox, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(outbox);
        // 「出庫を頼んだ」と記録してから、ロックを外して頼む（通信に失敗しても、頼んだものとして扱う）
        var station = await LockedAsync(() =>
        {
            if (!_ledger.TryFind(id, out var consumable) || consumable.Location is not AtStation at)
            {
                return null;
            }

            _ledger.RequestShipping(id);
            Record(id, [new ShipmentRequested(by)]);
            return at.Station;
        }, cancellationToken).ConfigureAwait(false);
        if (station is null)
        {
            return ShipmentResult.NotAtStation;
        }

        Defer(outbox, new OutboundCall(new StationPartner(station), ExternalCall.Shipment, ct => stations.RequestShipmentAsync(station, id, ct)), $"station:{station}");
        return ShipmentResult.Requested;
    }

    /// <summary>
    /// ステーションから消耗品が出た（人が任意に出したか、頼んだ出庫）。記録から消し、付いていた予約を解く。
    /// 記録上そのステーションになかったり、未登録だったりしたら、食い違いとして返す。
    /// </summary>
    public async Task<NotificationReport> ReportShippedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken)
    {
        var report = await LockedAsync(() =>
        {
            Station(station);
            if (Drop(id) is not { } consumable)
            {
                return new NotificationReport([id]);
            }

            _ledger.ReleaseAll(id);
            _ledger.ForgetArrival(id);
            _replenishment.ForgetArrivedUnregistered(id);
            return new NotificationReport(consumable.Location == new AtStation(station) ? [] : [id]);
        }, cancellationToken).ConfigureAwait(false);

        await PublishStockChangedAsync($"station:{station}", cancellationToken).ConfigureAwait(false);
        await PublishMismatchAsync(station, StationReportKind.Shipped, report, cancellationToken).ConfigureAwait(false);
        return report;
    }

    /// <summary>
    /// 未登録の ID を入庫する。品種の対応があればその品種の新品、なければ品種のわからない要確認の消耗品にする。
    /// </summary>
    private void RegisterArrival(ConsumableId id, AtStation location)
    {
        NoteStockArrived(location.Station); // 在庫が増えたので、また頼める
        if (_replenishment.TakeExpected(id, out var variety))
        {
            _persistence.RemoveExpectedArrival(id);
            var kind = VarietyKind(variety);
            var check = Unhandled(location.Station, kind) ? NeedsCheckReason.UnhandledKind : NeedsCheckReason.NotNeeded;
            Put(new ConsumableItem(id, variety, kind, ConsumableCondition.New, location, check));
        }
        else
        {
            Put(new ConsumableItem(id, null, null, ConsumableCondition.New, location, NeedsCheckReason.UnregisteredId));
        }

        NoteArrival(id, location);
        if (_ledger[id].Variety is { } arrived)
        {
            _replenishment.NoteReplenished(arrived);
        }
        else
        {
            _replenishment.NoteArrivedUnregistered(id);
        }
    }

    /// <summary>そのステーションが扱えない種類か（種類がわからなければ、扱えないとはしない）。</summary>
    private bool Unhandled(StationSerialNumber station, ConsumableKind? kind) => kind is not null && !Station(station).Handles(kind);

    private StationLayout Station(StationSerialNumber station) => _catalog.Station(station);
}
