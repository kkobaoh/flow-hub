using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using FlowHub.Consumables.Contracts;
using FlowHub.Dispatching.Contracts;
using Microsoft.Extensions.Logging;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Simulator;

/// <summary>
/// シミュレーターが通知を送る先（消耗品の管理）。テストで差し替えられるように、使う窓口だけを切り出す。
/// </summary>
public interface ISimulationTarget
{
    IReadOnlyList<StationSerialNumber> Stations { get; }

    /// <summary>その品種の消耗品の種類を扱うステーション。</summary>
    IReadOnlyList<StationSerialNumber> StationsHandling(VarietyId variety);

    /// <summary>受け渡しを終えた（積んだか降ろしたかと、出し入れした消耗品）。</summary>
    Task ReportTransferCompletedAsync(TransportId transport, TransferSide side, IReadOnlyList<ConsumableId> transferred, CancellationToken cancellationToken);

    /// <summary>入れ物の受け渡しを終えた（積んだか降ろしたかと、受け渡した入れ物の ID。消耗品のスタンダード）。</summary>
    Task ReportContainerTransferredAsync(TransportId transport, TransferSide side, ContainerId container, CancellationToken cancellationToken);

    /// <summary>装置が、届いた消耗品を、受け渡し部からストッカーのスロットに入れた。</summary>
    Task ReportStoredInStockerAsync(DeviceSerialNumber device, ConsumableId id, SlotRef slot, CancellationToken cancellationToken);

    Task ReportShippedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken);

    /// <summary>そのステーションにある、廃棄品にしてよい消耗品か（中古品で、人の確認を待っていない）。</summary>
    bool IsDiscardable(StationSerialNumber station, ConsumableId id);

    /// <summary>ステーションが、消耗品を廃棄品として排出した。</summary>
    Task ReportDiscardedFromStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken);

    void RegisterExpectedArrival(ConsumableId id, VarietyId variety);

    Task ReportReadAtStationAsync(StationSerialNumber station, ConsumableId id, CancellationToken cancellationToken);

    /// <summary>ステーションにある、届けられるその品種の新品（入庫した順）。</summary>
    IReadOnlyList<StationStock> GetStationStock(VarietyId variety);

    /// <summary>ステーションの、そのプレートの種類の空のプレートの枚数。</summary>
    int EmptyPlates(StationSerialNumber station, PlateTypeId plateType);

    Task<EmptyPlatesReportResult> ReportEmptyPlatesAsync(StationSerialNumber station, PlateTypeId plateType, int count, EmptyPlatesReportNumber number, CancellationToken cancellationToken);

    Task ReportPlateAnswerAsync(PlateRequestId request, PlateAnswer answer, CancellationToken cancellationToken);

    Task ReportPlateMadeAsync(PlateRequestId request, IReadOnlyList<ConsumableId> made, CancellationToken cancellationToken);

    /// <summary>頼まれたプレート（届け終えた、取りやめたなどで、なければ false）。</summary>
    bool TryGetPlateRequest(PlateRequestId request, [NotNullWhen(true)] out PlateRequestRecord? record);

    /// <summary>装置の置き場所にあるプレートの種類（プレートがなければ false）。</summary>
    bool TryGetPlacedPlate(DeviceSerialNumber device, int place, [NotNullWhen(true)] out PlateTypeId? plateType);

    Task ReportPlateRecoveryRequestedAsync(DeviceSerialNumber device, int place, CancellationToken cancellationToken);

    /// <summary>消耗品の品種（記録にないか、品種がわからなければ false）。</summary>
    bool TryGetVariety(ConsumableId id, [NotNullWhen(true)] out VarietyId? variety);
}

/// <summary>
/// 装置・ステーション・上位システムのシミュレーター。本物の通信ができるまで、ポートの仮の実装として使う（src/FlowHub.Simulator/README.md）。
/// 頼まれたら、設定の待ち時間のあとに、いつも頼んだとおりに完了を通知する。
/// </summary>
/// <remarks>
/// 通知を送ったあとは、組み立てが渡した後処理（ためたイベントを届ける）を呼ぶ。通知が失敗したら、ログに残して続ける。
/// </remarks>
public sealed partial class EquipmentSimulator(SimulatorOptions options, TimeProvider timeProvider, ILogger<EquipmentSimulator> logger)
    : ITransferGateway, IStationGateway, IUpstreamGateway
{
    private readonly Lock _lock = new();
    /// <summary>動いている頼みと、通知する時刻。</summary>
    private readonly Dictionary<Task, DateTimeOffset> _running = [];
    private readonly Dictionary<VarietyId, int> _serials = [];
    private int _replenishments;

    /// <summary>ステーションの在庫と空のプレートを読んで変える処理を、1つずつにする（同じ消耗品を2枚のプレートに載せないため）。</summary>
    private Task _stationWork = Task.CompletedTask;

    /// <summary>ステーションごとの、次に空のプレートの知らせに付ける番号（まだ知らせていなければ、振り直しの印から始める）。</summary>
    private readonly Dictionary<StationSerialNumber, long> _emptyPlateNumbers = [];

    /// <summary>装置から回収したプレートを運んでいる搬送と、そのプレートの種類（ステーションで降ろしたら、空のプレートが1枚増える）。</summary>
    private readonly Dictionary<TransportId, PlateTypeId> _recoveredPlates = [];

    /// <summary>画面の空のプレートの不足の知らせを見て、人が足しに行っているステーションとプレートの種類。</summary>
    private readonly HashSet<(StationSerialNumber Station, PlateTypeId PlateType)> _emptyPlatesComing = [];

    /// <summary>取り違えて知らせる入れ物（許可の入れ物の ID → 知らせる ID。照合の確かめのため）。</summary>
    private readonly Dictionary<ContainerId, ContainerId> _containerSwaps = [];
    private ISimulationTarget? _target;
    private Func<CancellationToken, Task> _afterNotified = _ => Task.CompletedTask;

    /// <summary>
    /// 通知を送る先と、通知のあとの後処理をつなぐ（消耗品の管理は、このシミュレーターを受け取って作るので、あとからつなぐ）。
    /// </summary>
    public void Attach(ISimulationTarget target, Func<CancellationToken, Task> afterNotified)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(afterNotified);
        _target = target;
        _afterNotified = afterNotified;
    }

    /// <summary>
    /// 通知する時刻が来た頼みが、すべて終わるまで待つ。時刻を手で進めるとき（テスト、早送りのシミュレーション）に、進めたあとで呼ぶ。
    /// </summary>
    public async Task WhenIdleAsync()
    {
        // 通知の中で次の頼みを足すことがあるので、通知する時刻が来た頼みがなくなるまで繰り返す。まだ時刻が来ていない頼みは待たない
        while (true)
        {
            Task[] due;
            lock (_lock)
            {
                var now = timeProvider.GetUtcNow();
                due = [.. _running.Where(r => r.Value <= now && !r.Key.IsCompleted).Select(r => r.Key)];
            }

            if (due.Length == 0)
            {
                return;
            }

            await Task.WhenAll(due).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <summary>
    /// 照合の確かめのため、この入れ物の受け渡しの完了を、ほかの ID で知らせる（取り違えた入れ物を受け渡したことにする）。1回知らせたら、もとに戻る。
    /// </summary>
    public void ReportContainerAs(ContainerId granted, ContainerId reported)
    {
        ArgumentNullException.ThrowIfNull(granted);
        ArgumentNullException.ThrowIfNull(reported);
        lock (_lock)
        {
            _containerSwaps[granted] = reported;
        }
    }

    /// <summary>受け渡しの許可（Equipment の受け渡しの窓口から）。中身で、装置のストッカー、ステーション、プレート、入れ物の受け渡しに分ける。</summary>
    /// <exception cref="ArgumentException">消耗品の受け渡しでない中身のとき。</exception>
    public Task GrantTransferAsync(TransferPartner partner, TransportId transport, TransferSide side, TransferContents contents, CancellationToken cancellationToken) => (partner, contents) switch
    {
        (StationTransferPartner, ContainerTransferContents { Container: var container }) => GrantContainerTransferAsync(options.StationTransferDelay, transport, side, container),
        (DeviceTransferPartner, ContainerTransferContents { Container: var container }) => GrantContainerTransferAsync(options.DeviceTransferDelay, transport, side, container),
        (DeviceTransferPartner { SerialNumber: var device }, StockerTransferContents { Cargo: var cargo }) => GrantStockerTransferAsync(device, transport, side, cargo),
        (StationTransferPartner { SerialNumber: var station }, StationTransferContents { Cargo: var cargo }) => GrantStationTransferAsync(station, transport, side, cargo),
        (DeviceTransferPartner { SerialNumber: var device }, DevicePlateTransferContents { Place: var place, Cargo: var cargo }) => GrantDevicePlateTransferAsync(device, transport, side, place, cargo),
        (StationTransferPartner { SerialNumber: var station }, StationPlateTransferContents { Request: var request }) => GrantStationPlateTransferAsync(station, transport, side, request),
        _ => throw new ArgumentException($"消耗品のシミュレーターで扱えない受け渡しです（{partner}、{contents}）。", nameof(contents)),
    };

    /// <summary>
    /// 入れ物の受け渡し（消耗品のスタンダード）。相手（ステーションか装置）の待ち時間のあとに、許可の入れ物の ID で完了を知らせる
    /// （取り違えるように頼まれていれば、ほかの ID で）。ステーションと装置は、受け渡しのやり取りだけをする。
    /// </summary>
    private Task GrantContainerTransferAsync(TimeSpan delay, TransportId transport, TransferSide side, ContainerId container)
    {
        ContainerId reported;
        lock (_lock)
        {
            reported = _containerSwaps.Remove(container, out var swapped) ? swapped : container;
        }

        return Later(delay, (target, token) => target.ReportContainerTransferredAsync(transport, side, reported, token));
    }

    private Task GrantStockerTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, IReadOnlyList<CargoSlot> cargo)
    {
        ArgumentNullException.ThrowIfNull(cargo);
        var ids = cargo.Select(c => c.Consumable).ToArray();
        return Later(options.DeviceTransferDelay, async (target, token) =>
        {
            await target.ReportTransferCompletedAsync(transport, side, ids, token).ConfigureAwait(false);
            if (side == TransferSide.Unload)
            {
                // 降ろしたものは、すぐに、指示された入れ先のスロットに入れたと知らせる（docs/domain/consumables.md「装置から受け取る情報」）
                foreach (var item in cargo)
                {
                    await target.ReportStoredInStockerAsync(device, item.Consumable, item.Slot, token).ConfigureAwait(false);
                }
            }
        });
    }

    private Task GrantStationTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, IReadOnlyList<ConsumableId> cargo)
    {
        ArgumentNullException.ThrowIfNull(cargo);
        var ids = cargo.ToArray();
        PlateTypeId? recovered;
        lock (_lock)
        {
            recovered = side == TransferSide.Unload && _recoveredPlates.Remove(transport, out var plateType) ? plateType : null;
        }

        return Later(options.StationTransferDelay, async (target, token) =>
        {
            await target.ReportTransferCompletedAsync(transport, side, ids, token).ConfigureAwait(false);
            if (recovered is { } plateType)
            {
                // 回収したプレートから消耗品をおろした。空のプレートは、ステーションが持つ
                await ChangeEmptyPlatesAsync(target, station, plateType, +1, token).ConfigureAwait(false);
            }

            if (side == TransferSide.Unload && ids.Any(id => target.IsDiscardable(station, id)))
            {
                await Later(options.DiscardDelay, (target, token) => DiscardAsync(target, station, ids, token)).ConfigureAwait(false);
            }
        });
    }

    /// <summary>戻ってきた消耗品のうち、廃棄品にしてよいものを排出したと知らせる（待つあいだに出庫したものや、人の確認を待つものは、知らせない）。</summary>
    private static async Task DiscardAsync(ISimulationTarget target, StationSerialNumber station, IReadOnlyList<ConsumableId> ids, CancellationToken cancellationToken)
    {
        foreach (var id in ids.Where(id => target.IsDiscardable(station, id)))
        {
            await target.ReportDiscardedFromStationAsync(station, id, cancellationToken).ConfigureAwait(false);
        }
    }

    Task IStationGateway.RequestShipmentAsync(StationSerialNumber station, ConsumableId consumable, CancellationToken cancellationToken) =>
        Later(options.ShipmentDelay, (target, token) => target.ReportShippedFromStationAsync(station, consumable, token));

    Task IUpstreamGateway.RequestReplenishmentAsync(VarietyId variety, int quantity, CancellationToken cancellationToken)
    {
        // 連番と、入れるステーションの順は、頼まれたときに決める（頼まれた順に振る）
        int order;
        lock (_lock)
        {
            order = _replenishments++;
        }

        var ids = Enumerable.Range(0, quantity).Select(_ => NextId(variety)).ToArray();
        return Later(options.ReplenishmentDelay, async (target, token) =>
        {
            if (ReplenishmentStation(target, variety, order) is not { } station)
            {
                // 入れる先がない。補充できないことを、わけと一緒に残す（2026-12-10 に決定）
                LogNoReplenishmentStation(logger, variety.ToString(), ids.Length);
                return;
            }

            foreach (var id in ids)
            {
                target.RegisterExpectedArrival(id, variety);
                await target.ReportReadAtStationAsync(station, id, token).ConfigureAwait(false);
            }
        });
    }

    /// <summary>
    /// 装置でのプレートの受け渡し。頼まれたとおりの完了を通知する。降ろしたら、使い終わる時間のあとにプレートごとの回収を指示する。
    /// 積んだら（回収）、そのプレートの種類を覚えておく（ステーションで降ろしたら、空のプレートが1枚増える）。
    /// </summary>
    private Task GrantDevicePlateTransferAsync(DeviceSerialNumber device, TransportId transport, TransferSide side, int place, IReadOnlyList<ConsumableId> cargo)
    {
        ArgumentNullException.ThrowIfNull(cargo);
        var ids = cargo.ToArray();
        var target = Target;
        if (side == TransferSide.Load && target.TryGetPlacedPlate(device, place, out var plateType))
        {
            lock (_lock)
            {
                _recoveredPlates[transport] = plateType;
            }
        }

        return Later(options.DeviceTransferDelay, async (target, token) =>
        {
            await target.ReportTransferCompletedAsync(transport, side, ids, token).ConfigureAwait(false);
            if (side == TransferSide.Unload)
            {
                await Later(options.PlateUseDuration, (target, token) => target.ReportPlateRecoveryRequestedAsync(device, place, token)).ConfigureAwait(false);
            }
        });
    }

    /// <summary>
    /// ステーションでのプレートの受け渡し。積むなら、作ったプレートの中身で完了を通知する。降ろすなら（届けずに返したプレート）、
    /// 中身で完了を通知して、空のプレートを1枚増やす。
    /// </summary>
    private Task GrantStationPlateTransferAsync(StationSerialNumber station, TransportId transport, TransferSide side, PlateRequestId request)
    {
        if (!Target.TryGetPlateRequest(request, out var record))
        {
            LogUnknownPlate(logger, request.ToString());
            return Task.CompletedTask;
        }

        var made = record.Made.ToArray();
        var plateType = record.PlateType;
        return Later(options.StationTransferDelay, async (target, token) =>
        {
            await target.ReportTransferCompletedAsync(transport, side, made, token).ConfigureAwait(false);
            if (side == TransferSide.Unload)
            {
                await ChangeEmptyPlatesAsync(target, station, plateType, +1, token).ConfigureAwait(false);
            }
        });
    }

    /// <summary>
    /// プレートの頼み。応答の待ち時間のあとに、作れるか（在庫と空のプレートがあるか）を応える。作れるなら、作る待ち時間のあとに、
    /// 指名したものと、そのステーションの在庫の入庫した順に載せて「できた」と知らせ、空のプレートを1枚減らす。
    /// </summary>
    Task IStationGateway.RequestPlatesAsync(StationSerialNumber station, IReadOnlyList<PlateOrder> orders, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(orders);
        PlateOrder[] batch = [.. orders];
        return Later(options.PlateAnswerDelay, async (target, token) =>
        {
            foreach (var order in batch)
            {
                var canMake = false;
                await OnStationAsync(() =>
                {
                    canMake = Pick(target, station, order) is not null;
                    return Task.CompletedTask;
                }).ConfigureAwait(false);
                await target.ReportPlateAnswerAsync(order.Id, canMake ? PlateAnswer.CanMake : PlateAnswer.CannotMake, token).ConfigureAwait(false);
                if (canMake)
                {
                    await Later(options.PlateMakeDelay, (target, token) => MakeAsync(target, station, order, token)).ConfigureAwait(false);
                }
            }
        });
    }

    /// <summary>
    /// 出す消耗品の頼み。すぐに、指名したものと、そのステーションの在庫の入庫した順（先入れ先出し）で選んだ ID を返す（除いてほしい ID は選ばない）。足りなければ、あるぶんだけ返す。
    /// </summary>
    Task<IReadOnlyList<ConsumableId>> IStationGateway.PickAsync(StationSerialNumber station, StationPickOrder order, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(order);
        var target = Target;
        var picked = new List<ConsumableId>(order.Designated);
        foreach (var count in order.Counts)
        {
            var designated = order.Designated.Count(id => target.TryGetVariety(id, out var variety) && variety == count.Variety);
            picked.AddRange(target.GetStationStock(count.Variety)
                .Where(s => s.Station == station && !picked.Contains(s.Consumable) && !order.Excluded.Contains(s.Consumable))
                .Select(s => s.Consumable)
                .Take(Math.Max(0, count.Count - designated)));
        }

        return Task.FromResult<IReadOnlyList<ConsumableId>>(picked);
    }

    /// <summary>
    /// 画面で、空のプレートが足りないと知らせた（上位システムへは送らない）。補充の待ち時間のあとに、知らせを見た人が空のプレートを1枚足したことにする
    /// （組み立てが、画面の知らせと同じイベントを受けて呼ぶ）。
    /// </summary>
    /// <remarks>足しに行っているあいだに、同じステーションとプレートの種類の知らせがまた来ても、重ねて足さない（足りなくなったら、また知らせが来る）。</remarks>
    public Task NoticeEmptyPlatesShortAsync(StationSerialNumber station, PlateTypeId plateType)
    {
        lock (_lock)
        {
            if (!_emptyPlatesComing.Add((station, plateType)))
            {
                return Task.CompletedTask;
            }
        }

        return Later(options.ReplenishmentDelay, (target, token) =>
        {
            lock (_lock)
            {
                _emptyPlatesComing.Remove((station, plateType));
            }

            return ChangeEmptyPlatesAsync(target, station, plateType, +1, token);
        });
    }

    private ISimulationTarget Target => _target ?? throw new InvalidOperationException("シミュレーターの通知先がつながっていません。");

    /// <summary>プレートを作る（載せるものを選び、できたと知らせ、空のプレートを1枚減らす）。もう作れなければ、作れないと知らせ直さず、ログに残す。</summary>
    private Task MakeAsync(ISimulationTarget target, StationSerialNumber station, PlateOrder order, CancellationToken cancellationToken) =>
        OnStationAsync(async () =>
        {
            if (Pick(target, station, order) is not { } made)
            {
                LogCannotMake(logger, order.Id.ToString(), station.ToString());
                return;
            }

            await target.ReportPlateMadeAsync(order.Id, made, cancellationToken).ConfigureAwait(false);
            await ChangeEmptyPlatesCoreAsync(target, station, order.PlateType, -1, cancellationToken).ConfigureAwait(false);
        });

    /// <summary>
    /// プレートに載せる消耗品を選ぶ。指名したものを先に、残りはそのステーションの在庫の入庫した順。在庫か空のプレートが足りなければ null。
    /// </summary>
    private static List<ConsumableId>? Pick(ISimulationTarget target, StationSerialNumber station, PlateOrder order)
    {
        if (target.EmptyPlates(station, order.PlateType) < 1)
        {
            return null;
        }

        var picked = new List<ConsumableId>(order.Designated);
        foreach (var content in order.Contents)
        {
            // 指名したものは、その品種の個数に入っている
            var designated = order.Designated.Count(id => target.TryGetVariety(id, out var variety) && variety == content.Variety);
            var wanted = Math.Max(0, content.Count - designated);
            var more = target.GetStationStock(content.Variety)
                .Where(s => s.Station == station && !picked.Contains(s.Consumable))
                .Select(s => s.Consumable)
                .Take(wanted)
                .ToArray();
            if (more.Length < wanted)
            {
                return null;
            }

            picked.AddRange(more);
        }

        return picked;
    }

    /// <summary>ステーションの空のプレートの枚数を増やすか減らして知らせる。</summary>
    private Task ChangeEmptyPlatesAsync(ISimulationTarget target, StationSerialNumber station, PlateTypeId plateType, int delta, CancellationToken cancellationToken) =>
        OnStationAsync(() => ChangeEmptyPlatesCoreAsync(target, station, plateType, delta, cancellationToken));

    /// <summary>ステーションの空のプレートの枚数を増やすか減らして知らせる（ステーションの処理の中で呼ぶ）。番号は、最初は振り直しの印、そのあと 1 から。</summary>
    private async Task ChangeEmptyPlatesCoreAsync(ISimulationTarget target, StationSerialNumber station, PlateTypeId plateType, int delta, CancellationToken cancellationToken)
    {
        var count = Math.Max(0, target.EmptyPlates(station, plateType) + delta);
        EmptyPlatesReportNumber number;
        lock (_lock)
        {
            var next = _emptyPlateNumbers.GetValueOrDefault(station);
            number = next == 0 ? EmptyPlatesReportNumber.Restart : EmptyPlatesReportNumber.From(next);
            _emptyPlateNumbers[station] = next + 1;
        }

        await target.ReportEmptyPlatesAsync(station, plateType, count, number, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>ステーションの在庫と空のプレートを読んで変える処理を、頼まれた順に1つずつ行う（前の処理が失敗しても、次は行う）。</summary>
    private Task OnStationAsync(Func<Task> work)
    {
        lock (_lock)
        {
            var run = _stationWork.ContinueWith(_ => work(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
            _stationWork = run;
            return run;
        }
    }

    Task IUpstreamGateway.NotifySetupErrorAsync(DeviceSerialNumber device, VarietyId variety, CancellationToken cancellationToken)
    {
        LogSetupError(logger, device.ToString(), variety.ToString());
        return Task.CompletedTask;
    }

    private ConsumableId NextId(VarietyId variety)
    {
        lock (_lock)
        {
            var serial = _serials.GetValueOrDefault(variety) + 1;
            _serials[variety] = serial;
            return new ConsumableId(string.Create(CultureInfo.InvariantCulture, $"SIM-{variety}-{serial}"));
        }
    }

    /// <summary>
    /// 補充を入れるステーション。設定がなければ、その品種の種類を扱うステーションのうち ID の順で一番目（なければ、すべてのうち一番目）。
    /// 補充を散らす設定なら、頼まれた順に替える。ステーションが1つもなければ null。
    /// </summary>
    /// <param name="order">何番目の補充の頼みか（0 から）。</param>
    private StationSerialNumber? ReplenishmentStation(ISimulationTarget target, VarietyId variety, int order)
    {
        if (options.ReplenishmentStation is { } configured)
        {
            return new StationSerialNumber(configured);
        }

        var handling = target.StationsHandling(variety);
        var candidates = (handling.Count > 0 ? handling : target.Stations).OrderBy(s => s.Value, StringComparer.Ordinal).ToArray();
        return candidates.Length == 0 ? null : candidates[options.SpreadReplenishment ? order % candidates.Length : 0];
    }

    /// <summary>待ち時間のあとに通知する。頼んだ側は待たせない。</summary>
    private Task Later(TimeSpan delay, Func<ISimulationTarget, CancellationToken, Task> notify)
    {
        var target = _target ?? throw new InvalidOperationException("シミュレーターの通知先がつながっていません。");
        var running = RunAsync(delay, target, notify);
        lock (_lock)
        {
            if (!running.IsCompleted)
            {
                _running[running] = timeProvider.GetUtcNow() + delay;
            }
        }

        _ = running.ContinueWith(
            finished =>
            {
                lock (_lock)
                {
                    _running.Remove(finished);
                }
            },
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return Task.CompletedTask;
    }

    private async Task RunAsync(TimeSpan delay, ISimulationTarget target, Func<ISimulationTarget, CancellationToken, Task> notify)
    {
        // 通知の失敗で止まらないよう、例外を投げない待ち方で待ち、失敗はログに残して続ける
        var notifying = NotifyAfterAsync(delay, target, notify);
        await notifying.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        if (notifying.Exception is { } failure)
        {
            LogNotifyFailed(logger, failure.InnerException ?? failure);
        }
    }

    private async Task NotifyAfterAsync(TimeSpan delay, ISimulationTarget target, Func<ISimulationTarget, CancellationToken, Task> notify)
    {
        await Task.Delay(delay, timeProvider, CancellationToken.None).ConfigureAwait(false);
        await notify(target, CancellationToken.None).ConfigureAwait(false);
        await _afterNotified(CancellationToken.None).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "シミュレーター：上位システムへの段取り替えのエラー（装置 {Device}、品種 {Variety}）を受けました。")]
    private static partial void LogSetupError(ILogger logger, string device, string variety);

    [LoggerMessage(Level = LogLevel.Warning, Message = "シミュレーター：頼まれたプレート {Request} は、もうありません。受け渡しの完了は知らせません。")]
    private static partial void LogUnknownPlate(ILogger logger, string request);

    [LoggerMessage(Level = LogLevel.Warning, Message = "シミュレーター：ステーション {Station} で、プレート {Request} を作れなくなりました（在庫か空のプレートが足りない）。")]
    private static partial void LogCannotMake(ILogger logger, string request, string station);

    [LoggerMessage(Level = LogLevel.Warning, Message = "シミュレーター：品種 {Variety} の補充（{Quantity} 個）を入れるステーションがありません。補充できないので、入庫の予定は出しません。")]
    private static partial void LogNoReplenishmentStation(ILogger logger, string variety, int quantity);

    [LoggerMessage(Level = LogLevel.Error, Message = "シミュレーター：通知に失敗しました。")]
    private static partial void LogNotifyFailed(ILogger logger, Exception exception);
}
