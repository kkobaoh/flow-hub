using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// ステーションに出す消耗品を頼む（docs/domain.md「搬送の優先度」）。どの消耗品を出すかはステーションが決め、システムは返った ID を確かめる。
/// </summary>
public sealed partial class ConsumablesService
{
    /// <summary>ステーションが出す消耗品の ID を返すのを待つ時間。過ぎたら、その回は届けない（設定。既定は 30秒）。</summary>
    public TimeSpan PickTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>画面で知らせた、ステーションと品種とわけ（そのステーションと品種でうまくいくまで、もう知らせない）。</summary>
    private readonly HashSet<(StationSerialNumber Station, VarietyId Variety, StationPickProblem Problem)> _pickNoticed = [];

    /// <summary>
    /// ステーションに、1往復ぶんの出す消耗品を頼み（ロックを持たずに）、返った ID を品種ごとに確かめる。
    /// 頼むときは、そのステーションにある、もうほかの往復に予約した（まだ積んでいない）ID を「除いてほしい ID」として添える（2026-12-05 に決定）。
    /// 決まった時間のうちに返ってこなければ、すべての品種をこの回は届けない。返った ID が記録上届けられないもの
    /// （そのステーションにない、要確認、予約済み、出庫を頼んだ、ほかの装置に指名した、できたプレートに載せた、品種が違う、数が合わない）なら、
    /// その品種はこの回は届けない。どちらも知らせる（ログは毎回、画面はステーションと品種ごとにうまくいくまで1回）。
    /// 予約は付けない（付けるのは <see cref="ReservePickedAsync"/>）。使わなかった ID は、ステーションに知らせない。
    /// </summary>
    /// <param name="device">届ける先の装置（その装置へ指名したものは、届けられる）。</param>
    public async Task<StationPickResult> PickAtStationAsync(StationSerialNumber station, DeviceSerialNumber device, StationPickOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(order);

        var excluded = Locked(() =>
        {
            Station(station);
            return (IReadOnlyList<ConsumableId>)[.. _ledger.Items
                .Where(c => c.Location == new AtStation(station) && _ledger.IsReservedForDelivery(c.Id))
                .Select(c => c.Id)
                .OrderBy(id => id.Value, StringComparer.Ordinal)];
        });
        var returned = await AskPickAsync(station, order with { Excluded = excluded }, cancellationToken).ConfigureAwait(false);
        var (result, firstTime) = Locked(() => CheckPick(station, device, order, returned, reserve: false));
        await PublishPickFailedAsync(station, result, returned, firstTime, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// ステーションが返した ID を、もう一度確かめて、届けられる品種のものに届ける予約を付ける（確かめるのと予約は、まとめて1回のロックの中で）。
    /// 返ったあとに、ほかの往復が予約を付けたなどで届けられなくなった品種は、この回は届けず、知らせる。
    /// </summary>
    /// <param name="picked">ステーションが返して、確かめた ID。</param>
    public async Task<StationPickResult> ReservePickedAsync(StationSerialNumber station, DeviceSerialNumber device, StationPickOrder order, IReadOnlyList<ConsumableId> picked, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(order);
        ArgumentNullException.ThrowIfNull(picked);

        var (result, firstTime) = Locked(() =>
        {
            // もう届けないと決めた品種（返ってこなかった、届けられなかった）は、確かめ直さない
            var asked = order with { Counts = [.. order.Counts.Where(c => picked.Any(id => _ledger.TryFind(id, out var item) && item.Variety == c.Variety))] };
            return CheckPick(station, device, asked, picked, reserve: true);
        });
        await PublishPickFailedAsync(station, result, picked, firstTime, cancellationToken).ConfigureAwait(false);
        return result;
    }

    /// <summary>
    /// 返った ID を品種ごとに確かめる（ロックの中で呼ぶ）。届けられる品種は、また知らせられるようにし、reserve なら届ける予約を付ける。
    /// </summary>
    /// <param name="returned">返った ID（返ってこなければ null）。</param>
    /// <returns>確かめた結果と、届けない品種を画面で知らせるか（そのステーションと品種で、うまくいってから初めてか）。</returns>
    private (StationPickResult Result, bool FirstTime) CheckPick(StationSerialNumber station, DeviceSerialNumber device, StationPickOrder order, IReadOnlyList<ConsumableId>? returned, bool reserve)
    {
        Station(station);
        Layout(device);
        var picked = new List<ConsumableId>();
        var refused = new List<VarietyId>();
        foreach (var count in order.Counts)
        {
            var ids = returned is null
                ? []
                : returned.Distinct().Where(id => _ledger.TryFind(id, out var item) && item.Variety == count.Variety).ToArray();
            if (returned is not null && ids.Length == count.Count && ids.All(id => CanPick(id, station, device)))
            {
                picked.AddRange(ids);
                _pickNoticed.RemoveWhere(n => n.Station == station && n.Variety == count.Variety); // うまくいったので、また知らせられる
            }
            else
            {
                refused.Add(count.Variety);
            }
        }

        if (reserve)
        {
            foreach (var id in picked)
            {
                _ledger.ReserveForDelivery(id, device);
            }
        }

        var problem = returned is null ? StationPickProblem.NoAnswer : StationPickProblem.Undeliverable;
        var first = refused.Select(v => _pickNoticed.Add((station, v, problem))).ToArray().Any(added => added);
        return (new StationPickResult(picked, refused), first);
    }

    /// <summary>届けない品種があれば知らせる（ロックの外で）。</summary>
    private async Task PublishPickFailedAsync(StationSerialNumber station, StationPickResult result, IReadOnlyList<ConsumableId>? returned, bool firstTime, CancellationToken cancellationToken)
    {
        if (result.Refused.Count == 0)
        {
            return;
        }

        await publisher.PublishAsync(
            new StationPickFailed(
                EventMetadata.Start($"station:{station}", timeProvider),
                station,
                result.Refused,
                returned is null ? StationPickProblem.NoAnswer : StationPickProblem.Undeliverable,
                returned ?? [],
                firstTime),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>ステーションに頼む（ロックの外で）。決まった時間で切る。返ってこなければ（つながらない、時間切れ）null。</summary>
    private async Task<IReadOnlyList<ConsumableId>?> AskPickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(PickTimeout, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await stations.PickAsync(station, order, linked.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // 返ってこなかったものとして扱う（この回は届けない。知らせるのは呼び出し元）
            return null;
        }
    }

    /// <summary>そのステーションから、その装置へ届けられる消耗品か（ロックの中で呼ぶ）。</summary>
    private bool CanPick(ConsumableId id, StationSerialNumber station, DeviceSerialNumber device) =>
        _ledger.TryFind(id, out var item)
        && item.Location == new AtStation(station)
        && _ledger.IsDeliverable(item)
        && !_ledger.IsReservedForDelivery(id)
        && (!_ledger.IsDesignated(id) || _ledger.DesignatedTo(device).Any(d => d.Id == id))
        && !IsOnMadePlate(id);
}
