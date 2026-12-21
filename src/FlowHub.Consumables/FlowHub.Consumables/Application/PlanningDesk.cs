using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 搬送計画への口：構成と消耗品の参照、不足と回収の判断、ステーションの在庫、届ける・回収する予約、補充の頼み、待っている・詰まりの知らせ。
/// </summary>
internal sealed class PlanningDesk(ConsumablesState state, ConsumablesOutbound outbound, IUpstreamGateway upstream)
{
    /// <summary>登録されている装置（登録した順）。</summary>
    public IReadOnlyList<DeviceSerialNumber> Devices => state.Locked(() => state.Catalog.Devices.Keys.ToArray());

    /// <summary>登録されているステーション（登録した順）。</summary>
    public IReadOnlyList<StationSerialNumber> Stations => state.Locked(() => state.Catalog.Stations.Keys.ToArray());

    public TransferEndpoint DeviceEndpoint(DeviceSerialNumber device) =>
        state.Locked(() => new TransferEndpoint(state.Layout(device).TransferPanel, Endpoints.Device(device)));

    public TransferEndpoint StationEndpoint(StationSerialNumber station) =>
        state.Locked(() => new TransferEndpoint(
            state.Catalog.Stations.TryGetValue(station, out var layout) ? layout.TransferPanel : throw new InvalidOperationException($"ステーション {station} は登録されていません。"),
            Endpoints.Station(station)));

    /// <summary>専用 AGV 搬送の消耗品の種類にあるキャリアの種類と、プレートを運ぶキャリアの種類（重ねず、ID の順）。AGV に付けるキャリアの種類は、ここから選ぶ。</summary>
    public IReadOnlyList<CarrierTypeId> CarrierTypes =>
        state.Locked(() => state.Catalog.Kinds.Values
            .Select(k => k.Carriage)
            .OfType<CarrierCarriage>()
            .Select(c => c.Carrier)
            .Concat(state.PlateCarrier is PlateCarrierSet plate ? [plate.Carrier] : [])
            .Distinct()
            .OrderBy(c => c.Value, StringComparer.Ordinal)
            .ToArray());

    /// <summary>品種が属する消耗品の種類。</summary>
    /// <exception cref="InvalidOperationException">品種が登録されていないとき。</exception>
    public ConsumableKind KindOf(VarietyId variety) => state.Locked(() => state.VarietyKind(variety));

    /// <summary>ステーションの選び方。</summary>
    public StationSelectionRule StationSelection => state.Locked(() => state.StationSelection);

    /// <summary>プレートを運ぶキャリアの種類。</summary>
    public PlateCarrier PlateCarrier => state.Locked(() => state.PlateCarrier);

    /// <summary>入れ物を運ぶために要る、構成の写し（消耗品のスタンダード。決め方は <see cref="ContainerSites"/>）。</summary>
    public ContainerSetup ContainerSetup() => state.Locked(() => ContainerSites.Setup(state.Catalog, state.PlateCarrier));

    /// <summary>その消耗品の種類を扱うステーション（ID の順）。</summary>
    public IReadOnlyList<StationSerialNumber> StationsHandling(ConsumableKind kind) => state.Locked(() =>
        state.Catalog.Stations.Values.Where(s => s.Handles(kind)).Select(s => s.Id).OrderBy(id => id.Value, StringComparer.Ordinal).ToArray());

    /// <summary>消耗品を出したステーション（回収したものを返す先）。ステーションにあるあいだや、記録にないものは、わからない。</summary>
    public ConsumableOrigin OriginOf(ConsumableId id) => state.Locked(() =>
        state.Ledger.OriginOf(id) is { } station ? ConsumableOrigin.From(station) : ConsumableOrigin.Unknown);

    /// <summary>消耗品の種類の設定。</summary>
    /// <exception cref="InvalidOperationException">消耗品の種類を決めていないとき。</exception>
    public ConsumableKindSettings SettingsOf(ConsumableKind kind) => state.Locked(() => state.KindSettings(kind));

    public ConsumableView GetConsumable(ConsumableId id) => state.Locked(() => ConsumableView.From(state.Consumable(id)));

    /// <summary>消耗品の今の様子。登録されていなければ（出庫して記録から消えたものなど）false。</summary>
    public bool TryGetConsumable(ConsumableId id, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ConsumableView? view)
    {
        var found = state.Locked(() => state.Ledger.Find(id));
        view = found is null ? null : ConsumableView.From(found);
        return found is not null;
    }

    public ConsumableLocation LocationOf(ConsumableId id) => state.Locked(() => state.Consumable(id).Location);

    public ConsumableVariety VarietyOf(ConsumableId id) => state.Locked(() => ConsumablesState.VarietyOf(state.Consumable(id)));

    public ConsumableVariety VarietyOrUnknown(ConsumableId id) =>
        state.Locked(() => state.Ledger.TryFind(id, out var consumable) ? ConsumablesState.VarietyOf(consumable) : ConsumableVariety.Unknown);

    public IReadOnlyList<ConsumableKind> KindsOf(IReadOnlyList<ConsumableId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return state.Locked(() => ids.Select(id => state.Consumable(id).Kind).OfType<ConsumableKind>().ToArray());
    }

    /// <summary>
    /// 装置の設定と中身を比べ、不足と回収を判断する。設定がまだない装置は、不足も回収もないものとする（不整合の回収だけを返す）。
    /// </summary>
    /// <remarks>
    /// 取り込み中の元のスロットは、届ける数の上限では空きとして数える（足りなければ入れ先に使うため）。
    /// </remarks>
    public DeviceNeeds EvaluateDevice(DeviceSerialNumber device) => state.Locked(() => state.Evaluate(device));

    /// <summary>
    /// 搬送計画が1回の判断に要る様子を、1回のロックで写す（装置ごとの受け渡し口・不足と回収・優先度、ステーション、種類と品種、
    /// ステーションの外にある消耗品を出したステーション）。装置ごとに何度もロックを取り直さないため（R1。もと #89）。
    /// </summary>
    public PlanningSnapshot ReadPlanningSnapshot() => state.Locked(() =>
    {
        var devices = state.Catalog.Devices.Keys
            .Select(device => new DevicePlanningView(
                device,
                new TransferEndpoint(state.Layout(device).TransferPanel, Endpoints.Device(device)),
                state.Evaluate(device),
                state.Catalog.Settings.TryGetValue(device, out var setting)
                    ? new Dictionary<VarietyId, DevicePriority>(setting.Priorities)
                    : new Dictionary<VarietyId, DevicePriority>()))
            .ToArray();
        var origins = state.Ledger.Items
            .Select(c => (c.Id, Station: state.Ledger.OriginOf(c.Id)))
            .Where(o => o.Station is not null)
            .ToDictionary(o => o.Id, o => o.Station!);
        return new PlanningSnapshot(
            devices,
            [.. state.Catalog.Stations.Values],
            new Dictionary<ConsumableKind, ConsumableKindSettings>(state.Catalog.Kinds),
            state.Catalog.Varieties.ToDictionary(v => v.Key, v => v.Value.Kind),
            origins);
    });

    /// <summary>
    /// 出した要求がまだ要るかを判断するための様子を、1回のロックで写す：運ぶもののぶんの予約を外して判断した装置の不足と回収と、
    /// 運ぶものの今の所在と品種。予約は元のとおりに戻す（そのあいだ、予約のない在庫はほかから見えない）。
    /// </summary>
    /// <exception cref="InvalidOperationException">登録されていない消耗品があるとき（予約は変えない）。</exception>
    public RequestNeeds EvaluateWithoutRequest(DeviceSerialNumber device, IReadOnlyList<ConsumableId> cargo)
    {
        ArgumentNullException.ThrowIfNull(cargo);
        return state.Locked(() =>
        {
            var states = cargo.Select(id => state.Consumable(id)).Select(c => new RequestCargoState(c.Id, c.Location, ConsumablesState.VarietyOf(c))).ToArray();
            return new RequestNeeds(state.Ledger.WithoutPlanned(cargo, () => state.Evaluate(device)), states);
        });
    }

    // ---- ステーションの在庫と予約 ----

    /// <summary>
    /// ステーションにある、届けられるその品種の新品（予約していないもの）。入庫した順に返す。
    /// </summary>
    /// <remarks>指名された消耗品は、指名した装置の候補（<see cref="ManualEntries.GetDesignated"/>）なので、ここには入れない。</remarks>
    public IReadOnlyList<StationStock> GetStationStock(VarietyId variety) => state.Locked(() =>
    {
        state.ForgetInvalidDesignations();
        return state.Ledger.Items
            .Where(c => c.Variety == variety && state.Ledger.IsFreeStock(c) && !state.IsOnMadePlate(c.Id))
            .OrderBy(c => state.Ledger.ArrivalOrder(c.Id))
            .Select(c => new StationStock(c.Id, ((AtStation)c.Location).Station))
            .ToArray();
    });

    /// <summary>
    /// 搬送を取りやめて、AGV が積んだまま止まっている消耗品（その搬送で積み込んだもの。ID の順）。
    /// </summary>
    public IReadOnlyList<CarriedConsumable> GetCarried(TransportId transport) => state.Locked(() =>
        state.Ledger.Carried(transport)
            .Select(c => new CarriedConsumable(
                c.Id,
                ConsumablesState.VarietyOf(c),
                Deliverable: c is { Condition: ConsumableCondition.New, NeedsCheck: false, Variety: not null },
                ReservedFor: state.Ledger.TryGetDeliveryTarget(c.Id, out var device) ? DeviceTarget.To(device) : DeviceTarget.None))
            .ToArray());

    /// <summary>
    /// 消耗品を、装置へ届けるものとして予約する。届ける途中の数に入り、ステーションの在庫から外れる。
    /// </summary>
    public void ReserveForDelivery(DeviceSerialNumber device, IReadOnlyList<ConsumableId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        state.Locked(() =>
        {
            state.Layout(device);
            foreach (var id in ids)
            {
                state.Consumable(id);
                state.Ledger.ReserveForDelivery(id, device);
            }
        });
    }

    /// <summary>
    /// 消耗品を、回収するものとして予約する。もう一度は回収を頼まず、不足の数にも空きの数にも入れない。
    /// </summary>
    public void ReserveForRecovery(IReadOnlyList<ConsumableId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        state.Locked(() =>
        {
            foreach (var id in ids)
            {
                state.Consumable(id);
                state.Ledger.ReserveForRecovery(id);
            }
        });
    }

    /// <summary>
    /// 届ける・回収する予約を解く（搬送の要求を取りやめたとき）。
    /// </summary>
    public void ReleaseReservations(IReadOnlyList<ConsumableId> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        state.Locked(() =>
        {
            foreach (var id in ids)
            {
                state.Ledger.ReleasePlanned(id);
            }
        });
    }

    /// <summary>
    /// 上位システムに補充を頼む。頼んでまだ入庫されていない数を引いたぶんだけ頼む（1以上のときだけ）。
    /// </summary>
    /// <param name="quantity">今足りない数。</param>
    public Task RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken) =>
        ConsumablesOutbound.SendingAsync(outbox => RequestReplenishmentAsync(variety, quantity, outbox, cancellationToken), cancellationToken);

    /// <inheritdoc cref="RequestReplenishmentAsync(VarietyId, int, CancellationToken)"/>
    /// <param name="outbox">頼む通信をためる先（呼び出す側が、ロックを外してから送る）。</param>
    public async Task RequestReplenishmentAsync(VarietyId variety, int quantity, OutboundCalls outbox, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantity);
        ArgumentNullException.ThrowIfNull(outbox);

        // 頼む数を決めて「頼んだ」と記録してから、ロックを外して頼む（通信に失敗しても、頼んだものとして扱う）
        var more = await state.LockedAsync(() => state.Replenishment.Request(variety, quantity), cancellationToken).ConfigureAwait(false);
        if (more > 0)
        {
            outbound.Defer(outbox, new OutboundCall(ExternalPartner.Upstream, ExternalCall.Replenishment, ct => upstream.RequestReplenishmentAsync(variety, more, ct)), CorrelationIds.Of("replenishment", variety));
        }
    }

    /// <summary>
    /// 画面から、その品種の補充を頼んでまだ入庫されていない数を 0 に戻す（頼みが失われたとき）。戻したら、判断にかかわる様子が変わったと知らせる
    /// （搬送計画が判断をやり直し、足りない数をまた頼む。docs/domain/consumables.md「届けるときの選び方」）。
    /// </summary>
    /// <returns>戻したか。補充を待っていなければ（もう 0）、何も変えずに断る。</returns>
    /// <exception cref="InvalidOperationException">知らない品種のとき（頼みの誤り）。</exception>
    public async Task<ReplenishmentResetResult> ResetReplenishmentWaitAsync(VarietyId variety, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(variety);
        var reset = await state.LockedAsync(() =>
        {
            state.VarietyKind(variety); // 知らない品種なら、頼みの誤り
            return state.Replenishment.ResetOutstanding(variety);
        }, cancellationToken).ConfigureAwait(false);

        if (!reset)
        {
            return ReplenishmentResetResult.NotWaiting;
        }

        await outbound.PublishStockChangedAsync(CorrelationIds.Of("replenishment", variety), cancellationToken).ConfigureAwait(false);
        return ReplenishmentResetResult.Reset;
    }

    /// <summary>
    /// 装置ごとの優先度（docs/domain/dispatching.md「搬送の優先度」）。ストッカーの設定のその品種の優先度で、設定していないか、設定にない品種なら順位なし。
    /// </summary>
    /// <exception cref="InvalidOperationException">装置が登録されていないとき。</exception>
    public DevicePriority PriorityOf(DeviceSerialNumber device, VarietyId variety) => state.Locked(() =>
    {
        state.Layout(device);
        return state.Catalog.Settings.TryGetValue(device, out var setting) ? setting.PriorityOf(variety) : DevicePriority.Unranked;
    });

    /// <summary>
    /// その消耗品の搬送を頼めずに、待っていることを知らせる（基本の原則5。消耗品とわけごとに、待ちはじめたときに1回）。
    /// </summary>
    public async Task NotifyTransportWaitingAsync(IReadOnlyList<ConsumableId> consumables, TransportWaitReason reason, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(consumables);
        var fresh = await state.LockedAsync(() => consumables.Where(id => state.Ledger.NoteWaiting(id, reason)).ToArray(), cancellationToken).ConfigureAwait(false);
        if (fresh.Length > 0)
        {
            await outbound.PublishAsync(
                new ConsumableTransportWaiting(EventMetadata.CreateRoot(CorrelationIds.Of("waiting", fresh[0]), state.Time), fresh, reason), cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task NotifyStockerJamsAsync(IReadOnlyList<StockerJam> jams, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(jams);
        var fresh = await state.LockedAsync(
            () =>
            {
                state.JamNoticed.IntersectWith(jams.Select(j => j.Device)); // 詰まりが解けた装置は、また知らせられる
                return jams.Where(j => state.JamNoticed.Add(j.Device)).ToArray();
            },
            cancellationToken).ConfigureAwait(false);
        foreach (var jam in fresh)
        {
            await outbound.PublishAsync(
                new StockerJammed(EventMetadata.CreateRoot(CorrelationIds.Of("stocker", jam.Device), state.Time), jam.Device, jam.Lacking), cancellationToken).ConfigureAwait(false);
        }
    }
}
