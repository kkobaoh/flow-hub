using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 装置からの通知（加工部への取り込み、ストッカーに戻した、照合のエラー、交換の完了、段取り替えのリクエスト）。
/// 装置が現物を見て知らせてくるので、記録と食い違っても通知を正として所在を更新する。
/// </summary>
public sealed partial class ConsumablesService
{
    /// <summary>
    /// 装置が、消耗品を加工部に取り込んだ（照合は装置で済んでいる）。中古品にして、元のスロットを覚える。
    /// </summary>
    public async Task<NotificationReport> ReportTakenIntoProcessingAsync(DeviceSerialNumber device, ConsumableId id, CancellationToken cancellationToken)
    {
        var report = await LockedAsync(() =>
        {
            Layout(device);
            var consumable = Consumable(id);
            var home = consumable.Location switch
            {
                InStocker stocker when stocker.Device == device => ProcessingHome.AtSlot(stocker.Slot),
                OnPlate plate when plate.Device == device => ProcessingHome.AtPlace(plate.Place),
                _ => ProcessingHome.Unknown,
            };

            Put(consumable with { Condition = ConsumableCondition.Used, Location = new InProcessing(device, home) });
            _ledger.ReleaseAll(id);
            return new NotificationReport(home == ProcessingHome.Unknown ? [id] : []);
        }, cancellationToken).ConfigureAwait(false);

        await PublishStockChangedAsync($"device:{device}", cancellationToken).ConfigureAwait(false);
        await PublishMismatchAsync(device, DeviceReportKind.TakenIntoProcessing, report, cancellationToken).ConfigureAwait(false);
        return report;
    }

    /// <summary>
    /// 装置が、届いた消耗品を、受け渡し部からストッカーに入れた（入れ先はシステムが指示するが、入れたスロットは知らせを正とする）。
    /// 記録上その装置の受け渡し部になかったとき（同じ知らせが重なって、もうそのスロットにあるときは除く）と、
    /// 入れたスロットに記録上別の消耗品があるとき（その消耗品は所在不明にする）は、食い違いとして返す。新品・中古品は変えない。
    /// </summary>
    /// <exception cref="InvalidOperationException">装置か消耗品が登録されていないとき。</exception>
    public async Task<NotificationReport> ReportStoredInStockerAsync(DeviceSerialNumber device, ConsumableId id, SlotRef slot, CancellationToken cancellationToken)
    {
        var report = await LockedAsync(() =>
        {
            EnsureSlot(device, slot);
            var consumable = Consumable(id);
            var mismatched = new List<ConsumableId>();
            var alreadyThere = consumable.Location is InStocker stocker && stocker.Device == device && stocker.Slot == slot;
            if (!alreadyThere && !(consumable.Location is AtTransferUnit unit && unit.Device == device))
            {
                mismatched.Add(id);
            }

            foreach (var other in AtSlot(device, slot).Where(c => c.Id != id).ToArray())
            {
                MarkLost(other.Id);
                mismatched.Add(other.Id);
            }

            Put(_ledger[id] with { Location = new InStocker(device, slot) });
            return new NotificationReport(mismatched);
        }, cancellationToken).ConfigureAwait(false);

        await PublishStockChangedAsync($"device:{device}", cancellationToken).ConfigureAwait(false);
        await PublishMismatchAsync(device, DeviceReportKind.StoredInStocker, report, cancellationToken).ConfigureAwait(false);
        return report;
    }

    /// <summary>
    /// 装置が、使い終わった中古品をストッカーに戻した（戻すスロットは装置が決める）。
    /// 戻したスロットに記録上別の消耗品があれば、その消耗品を所在不明にする。
    /// </summary>
    public async Task<NotificationReport> ReportReturnedToStockerAsync(DeviceSerialNumber device, ConsumableId id, SlotRef slot, CancellationToken cancellationToken)
    {
        var report = await LockedAsync(() =>
        {
            EnsureSlot(device, slot);
            var consumable = Consumable(id);
            var mismatched = new List<ConsumableId>();
            if (consumable.Location is not InProcessing processing || processing.Device != device)
            {
                mismatched.Add(id);
            }

            foreach (var other in AtSlot(device, slot).Where(c => c.Id != id).ToArray())
            {
                MarkLost(other.Id);
                mismatched.Add(other.Id);
            }

            Put(_ledger[id] with { Location = new InStocker(device, slot) });
            return new NotificationReport(mismatched);
        }, cancellationToken).ConfigureAwait(false);

        await PublishStockChangedAsync($"device:{device}", cancellationToken).ConfigureAwait(false);
        await PublishMismatchAsync(device, DeviceReportKind.ReturnedToStocker, report, cancellationToken).ConfigureAwait(false);
        return report;
    }

    /// <summary>
    /// プレートに載ったまま置く装置が、使い終わった消耗品を、加工部からプレートの置き場所に戻した（戻す置き場所は装置が決める。
    /// 元の置き場所でなくても、知らせを正とする）。記録ではその置き場所にプレートがなければ、回収の指示と同じく、
    /// 置き場所の設定からプレートの種類がわかれば、プレートがあるものとして記録を直して載せる。わからなければ、消耗品を所在不明にする。どちらも画面で知らせる。
    /// </summary>
    /// <exception cref="InvalidOperationException">装置が登録されていないとき。</exception>
    /// <exception cref="ArgumentOutOfRangeException">装置に、その置き場所がないとき。</exception>
    public async Task<NotificationReport> ReportReturnedToPlateAsync(DeviceSerialNumber device, ConsumableId id, int place, CancellationToken cancellationToken)
    {
        var (report, unrecorded, recorded) = await LockedAsync(() =>
        {
            if (!Layout(device).HasPlace(place))
            {
                throw new ArgumentOutOfRangeException(nameof(place), place, $"装置 {device} に、その置き場所はありません。");
            }

            var consumable = Consumable(id);
            var mismatched = new List<ConsumableId>();
            if (consumable.Location is not InProcessing processing || processing.Device != device)
            {
                mismatched.Add(id);
            }

            var unrecorded = !_platePlaces.IsPlaced(device, place);
            if (unrecorded)
            {
                if (PlateTypeOfSetting(device, place) is not { } plateType)
                {
                    // プレートの種類がわからないので、記録は直さない。戻した消耗品は、どこにあるかわからない（人が確かめる）
                    MarkLost(id);
                    mismatched.Add(id);
                    return (new NotificationReport([.. mismatched.Distinct()]), true, false);
                }

                // 装置の知らせを正として、プレートがあるものとして記録を直す
                _persistence.SavePlacedPlate(device, place, plateType);
                _platePlaces.Place(device, place, plateType);
            }

            Put(_ledger[id] with { Location = new OnPlate(device, place) });
            return (new NotificationReport(mismatched), unrecorded, unrecorded);
        }, cancellationToken).ConfigureAwait(false);

        if (unrecorded)
        {
            await publisher.PublishAsync(
                new UnrecordedPlateReported(EventMetadata.Start($"plate:{device}:{place}", timeProvider), device, place, recorded, UnrecordedPlateReport.ReturnedToPlate),
                cancellationToken).ConfigureAwait(false);
        }

        await PublishStockChangedAsync($"device:{device}", cancellationToken).ConfigureAwait(false);
        await PublishMismatchAsync(device, DeviceReportKind.ReturnedToPlate, report, cancellationToken).ConfigureAwait(false);
        return report;
    }

    /// <summary>
    /// 装置が、取り込もうとした消耗品の ID の照合が合わなかったと知らせてきた。
    /// 記録上そのスロットにあった消耗品と、読み取った消耗品を、どちらも所在不明にする。
    /// 読み取った消耗品は現物がスロットにあるので、人の確認が要るものとして、そのスロットにあるとする（不整合として回収する）。
    /// </summary>
    /// <param name="readId">装置が読み取った ID。未登録なら、品種のわからない消耗品として登録する。</param>
    public async Task ReportIdMismatchAsync(DeviceSerialNumber device, SlotRef slot, ConsumableId readId, CancellationToken cancellationToken)
    {
        await LockedAsync(() => ReplaceAtSlot(device, slot, readId), cancellationToken).ConfigureAwait(false);

        await PublishStockChangedAsync($"device:{device}", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 人が、照合が合わなかった消耗品を交換した。取り出された消耗品は所在不明にする。
    /// 交換後の消耗品も、人の確認が要るものとして、そのスロットにあるとする（不整合として回収する）。
    /// </summary>
    /// <param name="newId">交換後の消耗品の ID。未登録なら、品種のわからない消耗品として登録する。</param>
    public async Task ReportReplacedAsync(DeviceSerialNumber device, SlotRef slot, ConsumableId newId, CancellationToken cancellationToken)
    {
        await LockedAsync(() => ReplaceAtSlot(device, slot, newId), cancellationToken).ConfigureAwait(false);

        await PublishStockChangedAsync($"device:{device}", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 装置から、段取り替えのリクエストが来た。品種がストッカーの設定に含まれて（1個以上）いなければ、上位システムにエラーを知らせる。
    /// </summary>
    public async Task ReportSetupRequestedAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken)
    {
        // エラーを記録してから、ロックを外して上位システムに知らせる（通信に失敗しても、知らせたものとして扱う）
        var isError = await LockedAsync(() =>
        {
            Layout(device);
            var included = _catalog.Settings.TryGetValue(device, out var setting) && setting.Includes(variety);
            if (included)
            {
                _setupErrors.Remove(device); // リクエストが通ったら、前のエラーは片付いたものとする
                return false;
            }

            if (!_setupErrors.TryGetValue(device, out var errors))
            {
                errors = [];
                _setupErrors[device] = errors;
            }

            errors.Add(variety);
            return true;
        }, cancellationToken).ConfigureAwait(false);

        if (isError)
        {
            await SendAsync(
                [new OutboundCall(ExternalPartner.Upstream, ExternalCall.SetupError, ct => upstream.NotifySetupErrorAsync(device, variety, ct))],
                $"device:{device}",
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// スロットにあると記録されていたものを所在不明にし、現物（<paramref name="actual"/>）を、人の確認が要るものとしてそのスロットに置く。
    /// </summary>
    private void ReplaceAtSlot(DeviceSerialNumber device, SlotRef slot, ConsumableId actual)
    {
        EnsureSlot(device, slot);
        var recorded = AtSlot(device, slot).ToArray();
        var kind = _ledger.TryFind(actual, out var known)
            ? known.Kind
            : KindForUnknown(device, recorded);

        foreach (var lost in recorded.Where(c => c.Id != actual))
        {
            MarkLost(lost.Id);
        }

        var location = new LostInSlot(device, slot);
        Put(known is not null
            ? known with { Location = location, Check = NeedsCheckReason.IdMismatch }
            : new ConsumableItem(actual, null, kind, ConsumableCondition.New, location, NeedsCheckReason.IdMismatch));
        _ledger.ReleaseAll(actual);
    }

    /// <summary>
    /// 未登録の消耗品の消耗品の種類。記録上そのスロットにあった消耗品の消耗品の種類を使う。
    /// 記録上何もなければ、装置の設定にある消耗品の種類が1つだけならそれを使い、そうでなければエラーにする。
    /// </summary>
    private ConsumableKind KindForUnknown(DeviceSerialNumber device, ConsumableItem[] recorded)
    {
        if (recorded.Select(c => c.Kind).FirstOrDefault(k => k is not null) is { } known)
        {
            return known;
        }

        var kinds = _catalog.Settings.TryGetValue(device, out var setting)
            ? setting.Counts.Keys.Select(VarietyKind).Distinct().ToArray()
            : [];
        return kinds.Length == 1
            ? kinds[0]
            : throw new InvalidOperationException($"装置 {device} の消耗品の種類が1つに決まらないので、未登録の消耗品をどのキャリアで運ぶか決められません。");
    }

    /// <summary>そのスロットにあると記録されている消耗品（ストッカーにあるものと、現物がスロットにある所在不明のもの）。</summary>
    private IEnumerable<ConsumableItem> AtSlot(DeviceSerialNumber device, SlotRef slot) =>
        _ledger.Items.Where(c => c.Location == new InStocker(device, slot) || c.Location == new LostInSlot(device, slot));

    /// <summary>所在不明にし、付いていた予約を解く。</summary>
    private void MarkLost(ConsumableId id)
    {
        Put(_ledger[id] with { Location = new LostLocation() });
        _ledger.ReleaseAll(id);
    }

    private void EnsureSlot(DeviceSerialNumber device, SlotRef slot)
    {
        if (!Layout(device).AllSlots.Contains(slot))
        {
            throw new ArgumentOutOfRangeException(nameof(slot), slot, $"装置 {device} に、そのスロットはありません。");
        }
    }
}
