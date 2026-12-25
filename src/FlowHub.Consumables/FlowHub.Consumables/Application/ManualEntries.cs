using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 人が画面から記録を直す操作：在庫の手入力（消耗品の検索の画面からの、登録・直す・消す）と、届ける消耗品の指名。
/// 手入力は、人が記録を現物に合わせるための操作なので、直したら要確認を外し、付いていた予約と指名を解く。
/// 指名された消耗品は、その装置の不足を補うときに、先入れ先出しより先に使う。ほかの装置へは届けない。
/// </summary>
/// <remarks>
/// AGV を割り当て済みの搬送の予約が付いているかは、搬送の要求を持つ搬送計画が確かめてから呼ぶ。
/// 補充の入庫には数えない（補充の入庫は、ステーションが ID を読み取ったときだけ数える）。
/// </remarks>
internal sealed class ManualEntries(ConsumablesState state, ConsumablesOutbound outbound)
{
    /// <summary>
    /// 消耗品を手入力で登録する。所在は、ステーションか、装置のストッカーの空いているスロットか、プレートがある置き場所。
    /// ステーションに登録したら、入庫した日時は登録した日時にする。入庫の予定にあった ID なら、予定から外す。
    /// </summary>
    /// <exception cref="ArgumentException">所在がステーションでも、ストッカーのスロットでも、置き場所でもないとき（頼みの誤り）。</exception>
    /// <exception cref="InvalidOperationException">知らない品種、装置、ステーションのとき（頼みの誤り）。</exception>
    public async Task<ManualEntryResult> RegisterManuallyAsync(
        ConsumableId id, VarietyId variety, ConsumableCondition condition, ConsumableLocation location, OperatorName by, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(by);
        var result = await state.LockedAsync(() =>
        {
            var kind = state.VarietyKind(variety);
            EnsureManualLocation(location);
            if (state.Ledger.Contains(id))
            {
                return ManualEntryResult.AlreadyRegistered;
            }

            if (PlaceRefusal(location, kind, except: null) is { } refusal)
            {
                return refusal;
            }

            if (state.Replenishment.CancelExpectation(id))
            {
                state.Save(p => p.RemoveExpectedArrival(id));
            }

            state.Ledger.Put(new ConsumableItem(id, variety, kind, condition, location));
            state.ForgetDiscarded(id);
            state.Record(id, [new ManuallyRegistered(by, variety, condition, location)]);
            state.NoteArrival(id, location);
            state.NoteStockArrivedAt(location); // ステーションに登録したら、在庫が増えたので、また頼める
            return ManualEntryResult.Saved;
        }, cancellationToken).ConfigureAwait(false);

        await PublishIfSavedAsync(result, id, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// 消耗品の記録を手入力で直す（品種、新品か中古品か、所在）。要確認を外し、付いていた予約と指名を解く。
    /// ステーションのまま直したときは入庫した日時を変えず、ほかからステーションへ直したときは直した日時にする。
    /// </summary>
    public async Task<ManualEntryResult> EditManuallyAsync(
        ConsumableId id, VarietyId variety, ConsumableCondition condition, ConsumableLocation location, OperatorName by, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(by);
        var result = await state.LockedAsync(() =>
        {
            var kind = state.VarietyKind(variety);
            EnsureManualLocation(location);
            if (EditRefusal(id) is { } refusal)
            {
                return refusal;
            }

            if (PlaceRefusal(location, kind, except: id) is { } notHere)
            {
                return notHere;
            }

            var before = state.Ledger[id];
            state.Ledger.Put(before with { Variety = variety, Kind = kind, Condition = condition, Location = location, Check = NeedsCheckReason.NotNeeded });
            state.Record(id, [new ManuallyEdited(by, variety, condition, location), .. HistoryChanges.CheckChanges(before.Check, NeedsCheckReason.NotNeeded)]);
            state.Ledger.ReleaseAll(id);
            state.Ledger.ForgetDesignation(id);
            state.Replenishment.ForgetArrivedUnregistered(id);
            if (before.Location != location)
            {
                state.Ledger.ForgetArrival(id);
                state.NoteArrival(id, location);
            }

            state.NoteStockArrivedAt(location); // ステーションのものを直したら（要確認を外した、品種を直した、など）、届けられる在庫が増えうるので、また頼める
            return ManualEntryResult.Saved;
        }, cancellationToken).ConfigureAwait(false);

        await PublishIfSavedAsync(result, id, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// 消耗品の記録を手入力で消す。付いていた予約と指名を解く。
    /// </summary>
    public async Task<ManualEntryResult> DeleteManuallyAsync(ConsumableId id, OperatorName by, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(by);
        var result = await state.LockedAsync(() =>
        {
            if (EditRefusal(id) is { } refusal)
            {
                return refusal;
            }

            state.Ledger.ReleaseAll(id);
            state.Ledger.ForgetDesignation(id);
            state.Ledger.ForgetArrival(id);
            state.Replenishment.ForgetArrivedUnregistered(id);
            state.Ledger.Erase(id);
            state.Record(id, [new ManuallyDeleted(by)]);
            return ManualEntryResult.Saved;
        }, cancellationToken).ConfigureAwait(false);

        await PublishIfSavedAsync(result, id, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// 直したり消したりできない理由。記録にない、AGV の中・加工部・受け渡し部にある、出庫を頼んだもの。できるなら null。
    /// </summary>
    private ManualEntryResult? EditRefusal(ConsumableId id)
    {
        if (!state.Ledger.TryFind(id, out var consumable))
        {
            return ManualEntryResult.NotFound;
        }

        return consumable.Location is OnAgv or InProcessing or AtTransferUnit || state.Ledger.IsShipping(id)
            ? ManualEntryResult.NotEditable
            : null;
    }

    /// <summary>手入力で選べる所在（ステーションか、装置のストッカーのスロットか、プレートの置き場所）か確かめる。</summary>
    private void EnsureManualLocation(ConsumableLocation location)
    {
        switch (location)
        {
            case AtStation at:
                state.Station(at.Station);
                break;
            case InStocker stocker:
                state.EnsureSlot(stocker.Device, stocker.Slot);
                break;
            case OnPlate plate:
                state.EnsurePlace(plate.Device, plate.Place);
                break;
            default:
                throw new ArgumentException($"手入力で選べる所在は、ステーションか、装置のストッカーのスロットか、プレートの置き場所です（{location}）。", nameof(location));
        }
    }

    /// <summary>手入力で選んだ所在に、その種類の消耗品を入れられない理由（スロットがふさがっている、プレートに載せられない）。入れられるなら null。</summary>
    /// <param name="except">直す消耗品（登録なら null）。</param>
    private ManualEntryResult? PlaceRefusal(ConsumableLocation location, ConsumableKind kind, ConsumableId? except)
    {
        switch (location)
        {
            case InStocker slot:
                return SlotPlanner.IsTaken(slot, except, state.Ledger.Items, state.Pending.Values) ? ManualEntryResult.SlotTaken : null;
            case OnPlate plate:
                var others = state.Ledger.Items
                    .Where(c => c.Id != except && (c.Location == plate || ConsumablesState.IsTakenFrom(c, plate)))
                    .Select(c => c.Kind)
                    .ToArray();
                return PlateEntry.Refusal(
                    state.PlatePlaces.PlacedType(plate.Device, plate.Place),
                    state.PlatePlaces.NeedsCheck(plate.Device, plate.Place),
                    state.KindSettings(kind),
                    others,
                    type => state.Catalog.PlateTypes[type].Capacity,
                    staying: except is not null && state.Ledger[except].Location == plate);
            default:
                return null;
        }
    }

    private Task PublishIfSavedAsync(ManualEntryResult result, ConsumableId id, CancellationToken cancellationToken) =>
        result == ManualEntryResult.Saved ? outbound.PublishStockChangedAsync(CorrelationIds.Of("manual", id), cancellationToken) : Task.CompletedTask;

    /// <summary>
    /// 届ける消耗品を指名する。ステーションにある、要確認でない新品で、届ける予約も出庫の頼みも指名もないものに限る（登録されていないものも、指名できないものとして断る）。
    /// </summary>
    public DesignationResult Designate(DeviceSerialNumber device, ConsumableId id, OperatorName by) =>
        state.Locked(() =>
        {
            ArgumentNullException.ThrowIfNull(by);
            state.Layout(device);
            if (!state.Ledger.Designate(id, device))
            {
                return DesignationResult.NotDesignatable;
            }

            state.Record(id, [new Designated(by, device)]);
            return DesignationResult.Designated;
        });

    /// <summary>指名を取り消す。割り当て前かどうかは、搬送の要求を持つ搬送計画が確かめてから呼ぶ。</summary>
    public void CancelDesignation(ConsumableId id, OperatorName by) =>
        state.Locked(() =>
        {
            ArgumentNullException.ThrowIfNull(by);
            if (state.Ledger.CancelDesignation(id, out var device))
            {
                state.Record(id, [new DesignationCanceled(by, device)]);
            }
        });

    /// <summary>指名されているか（条件に合わなくなった指名は外れている）。</summary>
    public bool IsDesignated(ConsumableId id) =>
        state.Locked(() =>
        {
            state.ForgetInvalidDesignations();
            return state.Ledger.IsDesignated(id);
        });

    /// <summary>
    /// その装置へ届けるように指名された、その品種の消耗品のうち、予約していないもの（入庫した順）。
    /// </summary>
    public IReadOnlyList<ConsumableId> GetDesignated(DeviceSerialNumber device, VarietyId variety) =>
        state.Locked(() =>
        {
            state.ForgetInvalidDesignations();
            return state.Ledger.UnreservedDesignated(device, variety);
        });
}
