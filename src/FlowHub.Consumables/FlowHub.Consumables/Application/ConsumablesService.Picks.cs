using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// ステーションに出す消耗品を頼む（docs/domain.md「搬送の優先度」）。どの消耗品を出すかはステーションが決め、システムは返った ID を確かめる。
/// </summary>
public sealed partial class ConsumablesService
{
    /// <summary>ステーションが出す消耗品の ID を返すのを待つ時間。過ぎたら、その回は届けない（設定。既定は 30秒）。</summary>
    public TimeSpan PickTimeout { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>画面で知らせた、ステーションと品種とわけ（そのステーションと品種でうまくいくまで、もう知らせない）。</summary>
    private readonly HashSet<(StationId Station, VarietyId Variety, StationPickProblem Problem)> _pickNoticed = [];

    /// <summary>
    /// ステーションに、1往復ぶんの出す消耗品を頼み（ロックを持たずに）、返った ID を品種ごとに確かめる。
    /// 決まった時間のうちに返ってこなければ、すべての品種をこの回は届けない。返った ID が記録上届けられないもの
    /// （そのステーションにない、要確認、予約済み、出庫を頼んだ、ほかの装置に指名した、できたプレートに載せた、品種が違う、数が合わない）なら、
    /// その品種はこの回は届けない。どちらも知らせる（ログは毎回、画面はステーションと品種ごとにうまくいくまで1回）。
    /// 予約は付けない（付けるのは、呼び出す側が搬送を頼むとき）。使わなかった ID は、ステーションに知らせない。
    /// </summary>
    /// <param name="device">届ける先の装置（その装置へ指名したものは、届けられる）。</param>
    public async Task<StationPickResult> PickAtStationAsync(StationId station, DeviceId device, StationPickOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(station);
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(order);

        var returned = await AskPickAsync(station, order, cancellationToken).ConfigureAwait(false);
        var (result, firstTime) = Locked(() =>
        {
            Station(station);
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

            var problem = returned is null ? StationPickProblem.NoAnswer : StationPickProblem.Undeliverable;
            var first = refused.Select(v => _pickNoticed.Add((station, v, problem))).ToArray().Any(added => added);
            return (new StationPickResult(picked, refused), first);
        });

        if (result.Refused.Count > 0)
        {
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

        return result;
    }

    /// <summary>ステーションに頼む（ロックの外で）。決まった時間で切る。返ってこなければ（つながらない、時間切れ）null。</summary>
    private async Task<IReadOnlyList<ConsumableId>?> AskPickAsync(StationId station, StationPickOrder order, CancellationToken cancellationToken)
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
    private bool CanPick(ConsumableId id, StationId station, DeviceId device) =>
        _ledger.TryFind(id, out var item)
        && item.Location == new AtStation(station)
        && _ledger.IsDeliverable(item)
        && !_ledger.IsReservedForDelivery(id)
        && (!_ledger.IsDesignated(id) || _ledger.DesignatedTo(device).Any(d => d.Id == id))
        && !IsOnMadePlate(id);
}
