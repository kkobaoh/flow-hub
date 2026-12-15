using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>
/// 登録した AGV ごとの、配車の情報（キャリアの種類、充電の値と様子、割り当てている搬送、ものを積んだまま止まっているか）。
/// </summary>
internal sealed class AgvDispatch
{
    public AgvDispatch(AgvSerialNumber id, CarrierTypeId carrier, ChargingPolicy policy, AgvCharging charging)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentNullException.ThrowIfNull(carrier);
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(charging);
        Id = id;
        Carrier = carrier;
        Charging = charging;
        Charging.ChangePolicy(policy); // 充電の値は、充電の判断の側の1か所にだけ持つ
    }

    public AgvSerialNumber Id { get; }

    /// <summary>キャリアの種類（AGV の登録を変えたら、<see cref="ChangeCarrier"/> で置き換える）。</summary>
    public CarrierTypeId Carrier { get; private set; }

    /// <summary>充電の値（AGV の種類の値を変えたら、<see cref="ChangePolicy"/> で置き換える）。</summary>
    public ChargingPolicy Policy => Charging.Policy;

    public AgvCharging Charging { get; }

    /// <summary>割り当てている搬送（中断したものも含む）。なければ null。</summary>
    public Transport? Active { get; private set; }

    /// <summary>搬送を取りやめて、ものを積んだまま止まっている（届けるか返すまで、ほかの搬送を割り当てない）。</summary>
    public bool Loaded { get; private set; }

    /// <summary>キャリアの種類を置き換える（AGV の登録を変えたとき）。次の割り当てから効く。</summary>
    public void ChangeCarrier(CarrierTypeId carrier) => Carrier = carrier ?? throw new ArgumentNullException(nameof(carrier));

    /// <summary>充電の値を置き換える（AGV の種類の値を変えたとき）。次の充電残量の知らせから効く。</summary>
    public void ChangePolicy(ChargingPolicy policy) => Charging.ChangePolicy(policy);

    /// <summary>
    /// 搬送を割り当てる。急ぎの搬送への付け替えなら、外した搬送（<paramref name="released"/>）の代わりに割り当てる。
    /// </summary>
    /// <exception cref="InvalidOperationException">この AGV に割り当てた搬送でないとき。外した搬送でない搬送を、まだ割り当てているとき。</exception>
    public void Assign(Transport transport, Transport? released)
    {
        ArgumentNullException.ThrowIfNull(transport);
        if (transport.AssignedAgv != Id)
        {
            throw new InvalidOperationException($"搬送 {transport.Id} は {Id} に割り当てた搬送ではありません。");
        }

        if (Active is not null && Active != released)
        {
            throw new InvalidOperationException($"{Id} には、まだ搬送 {Active.Id} を割り当てています。");
        }

        Active = transport;
    }

    /// <summary>
    /// 搬送を終えた（完了した、取りやめた）。割り当てを外し、ものを積んだまま止まっているかを覚える。
    /// </summary>
    /// <param name="stillLoaded">まだものを積んだままか（取りやめで積んだまま止まった、一部だけ降ろした）。</param>
    public void FinishTransport(bool stillLoaded)
    {
        Active = null;
        Loaded = stillLoaded;
    }

    /// <summary>
    /// 割り当ての候補。待機中で、オートで、キャリアを上げていて、搬送を割り当てておらず、充電にかかわっておらず、通信が切れているおそれのない AGV だけを、空いているものとする。
    /// 位置がわからない AGV は候補にしない（null）。充電残量の通知がまだ届いていない AGV は、空いているものにしない（わからないものは使わない）。
    /// </summary>
    /// <param name="view">交通整理が持つ、その AGV の今の様子。</param>
    public AgvCandidate? CandidateFrom(AgvView view) => CandidateFrom(view, approaching: false);

    /// <inheritdoc cref="CandidateFrom(AgvView)"/>
    /// <param name="view">交通整理が持つ、その AGV の今の様子。</param>
    /// <param name="approaching">
    /// 寄せておく頼みで、寄せる先へ向かっている途中か（docs/domain/host-link.md「コネクテッドの中身」の「先回り」）。向かっている途中なら、走っていても空いているものとする
    /// （先回りは、いつでも搬送に譲る。行き先は、交通整理が、渡した区間を走り終えたところから変える）。
    /// </param>
    public AgvCandidate? CandidateFrom(AgvView view, bool approaching)
    {
        ArgumentNullException.ThrowIfNull(view);
        if (view.Position is not KnownAgvPosition position)
        {
            return null;
        }

        var isIdle = (view.State == AgvState.Idle || (approaching && view.State == AgvState.Moving))
            && view.Control == ControlStatus.Auto
            && view.CarrierRaised
            && Active is null
            && Charging.State == ChargingState.Normal
            && Charging.BatteryPercent is not null // 充電残量がわからない AGV には、割り当てない（基本の原則2）
            && !view.ContactMaybeLost; // 通信が切れているおそれのある AGV には、新しい搬送を割り当てない（docs/domain/traffic.md「AGV との通信」）

        return new AgvCandidate(
            Id,
            new Pose(position.Panel.Value, position.Heading.Degrees),
            isIdle,
            Charging.BatteryPercent ?? 100,
            Charging.RecoveringCharge,
            Policy,
            Carrier,
            view.CumulativeDistanceMm,
            Loaded,
            view.CanTravelSpecialTransfer)
        {
            // 急ぎの搬送へ付け替えてよい状態（docs/domain/dispatching.md「急ぎの搬送への付け替え」。今の搬送の段階は、搬送の側で確かめる）
            Reassignable = Active is not null
                && view.State is AgvState.Moving or AgvState.Idle
                && view.Control == ControlStatus.Auto
                && Charging.State == ChargingState.Normal
                && Charging.BatteryPercent is not null
                && !view.ContactMaybeLost, // 付け替えも新しい搬送の割り当てなので、通信が切れているおそれのある AGV にはしない
        };
    }

    /// <summary>
    /// ものを積んだまま止まっていて、充電を始めたか（届ける・返すより充電を先にした。積んだまま充電を待つことを、待ちはじめに1回知らせる）。
    /// 充電を始める判断は、充電の状態が通常から変わるときにだけ返るので、1回の充電で1回だけ真になる。
    /// </summary>
    /// <param name="decision">充電残量が変わった、搬送を終えたときの充電の判断。</param>
    public bool StartsChargingWhileLoaded(ChargingDecision decision) =>
        Loaded && Active is null && decision is ChargingDecision.FindPort or ChargingDecision.ChargeInPlace;

    /// <summary>充電の判断に使う AGV の様子（充電ピンのあるパネルにいるか、搬送の途中か）。</summary>
    public AgvSituation SituationOn(AgvView view, MapSnapshot map)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(map);
        var onPin = view.Position is KnownAgvPosition position && map.Panels.Any(p => p.Id == position.Panel && p.HasChargingPin);
        return new AgvSituation(onPin, Active is not null);
    }
}

/// <summary>搬送の一時停止の外し方。</summary>
internal static class TransportResumption
{
    /// <summary>
    /// 一時停止の理由を外して、続きのコマンドを返す。理由がすべて外れて移動の段階なら、もう一度行き先へ向かわせる
    /// （停止中に待機パネルへ動かしたり、その場に止めたりして、行き先を上書きしたかもしれないため）。
    /// </summary>
    public static IReadOnlyList<TransportAction> Resume(Transport transport, PauseReason reason)
    {
        ArgumentNullException.ThrowIfNull(transport);
        var actions = transport.Resume(reason);
        return actions.Count == 0 && !transport.IsPaused && transport.CurrentMove() is { } move ? [move] : actions;
    }
}

/// <summary>停止にしたときに止める先の候補（選ぶ順）。</summary>
/// <param name="Pins">充電ピンのある待機パネル。</param>
/// <param name="Standbys">充電ピンのない待機パネル。</param>
/// <param name="Transfers">受け渡しパネル。</param>
internal sealed record ParkingSpots(IReadOnlyList<PanelId> Pins, IReadOnlyList<PanelId> Standbys, IReadOnlyList<PanelId> Transfers)
{
    /// <summary>すべての候補（選ぶ順）。</summary>
    public IReadOnlyList<PanelId> All => [.. Pins, .. Standbys, .. Transfers];
}

/// <summary>
/// スタートから停止にしたときに、通路にいる AGV を止める先の決め方（docs/domain/dispatching.md「スタートから停止にしたとき」）。副作用のない計算。
/// 交通整理に聞くこと（予約、移動コスト）は、引数の関数で受け取る。
/// </summary>
internal static class ParkingPlanner
{
    /// <summary>通路のパネル。特殊消耗品受け渡しパネルは通過できるので、通路と同じに扱う。</summary>
    public static IReadOnlySet<PanelId> CorridorOf(MapSnapshot map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return map.Panels.Where(p => p.Type is PanelType.Normal or PanelType.SpecialTransfer).Select(p => p.Id).ToHashSet();
    }

    /// <summary>止める先の候補：充電ピンのある待機パネル、ほかの待機パネル、受け渡しパネル。</summary>
    public static ParkingSpots SpotsOf(MapSnapshot map)
    {
        ArgumentNullException.ThrowIfNull(map);
        return new ParkingSpots(
            [.. map.Panels.Where(p => p.Type == PanelType.Standby && p.HasChargingPin).Select(p => p.Id)],
            [.. map.Panels.Where(p => p.Type == PanelType.Standby && !p.HasChargingPin).Select(p => p.Id)],
            [.. map.Panels.Where(p => p.Type == PanelType.Transfer).Select(p => p.Id)]);
    }

    /// <summary>空いていないパネル：AGV がいる・止まるところと、充電ポートへ向かっている先。</summary>
    public static HashSet<PanelId> TakenBy(IEnumerable<(AgvDispatch Agv, AgvView View)> agvs)
    {
        var all = agvs.ToArray();
        var taken = new HashSet<PanelId>(all
            .SelectMany(a => new[] { a.View.Position, a.View.StopsAt })
            .OfType<KnownAgvPosition>()
            .Select(position => position.Panel));
        taken.UnionWith(all.Select(a => a.Agv.Charging.Port).OfType<PanelId>());
        return taken;
    }

    /// <summary>
    /// 待機パネルへ動かす AGV か。システムが動かす（オートか割り当て停止）、止まれる最初の位置が通路、
    /// 走れる状態（待機中か走行中。緊急停止中は含めない）、充電ポートへ向かっていない・充電していない、のすべてを満たすもの。
    /// </summary>
    public static bool ShouldPark(AgvDispatch agv, AgvView view, IReadOnlySet<PanelId> corridor) =>
        IsSystemMovedInCorridor(view, corridor)
        && view.State is AgvState.Idle or AgvState.Moving
        && !IsCharging(agv);

    /// <summary>
    /// 通路で緊急停止中の、システムが動かす AGV か（充電ポートへ向かっているものは除く）。待機パネルへ向かわせず、
    /// アラームクリアのあとも続きを走らないように、その場を行き先にしておく。
    /// </summary>
    public static bool IsStoppedInCorridor(AgvDispatch agv, AgvView view, IReadOnlySet<PanelId> corridor) =>
        IsSystemMovedInCorridor(view, corridor)
        && view.State == AgvState.EmergencyStopped
        && !IsCharging(agv);

    /// <summary>空いていて行ける候補のうち、一番近いもの（同じならパネルの ID の順）。なければ null。</summary>
    /// <param name="cost">そのパネルまでの移動コスト（行けなければ null）。</param>
    public static (PanelId Panel, TimeSpan Cost)? Nearest(IEnumerable<PanelId> panels, Func<PanelId, bool> isFree, Func<PanelId, TimeSpan?> cost) =>
        panels
            .Where(isFree)
            .Select(panel => (Panel: panel, Cost: cost(panel)))
            .Where(c => c.Cost is not null)
            .Select(c => (c.Panel, Cost: c.Cost!.Value))
            .OrderBy(c => c.Cost)
            .ThenBy(c => c.Panel.Value, StringComparer.Ordinal)
            .Cast<(PanelId, TimeSpan)?>()
            .FirstOrDefault();

    /// <summary>
    /// 止める先を決める順。取り合うときは、充電残量が少ない AGV（わからなければ最後）、同じなら空いている候補に近い AGV、同じなら ID の順。
    /// </summary>
    /// <param name="nearestCost">その AGV から、空いている候補のうち一番近いものまでの移動コスト（なければ null）。</param>
    public static IReadOnlyList<AgvSerialNumber> Order(IEnumerable<AgvDispatch> parking, Func<AgvSerialNumber, TimeSpan?> nearestCost) =>
        [.. parking
            .OrderBy(agv => agv.Charging.BatteryPercent is null)
            .ThenBy(agv => agv.Charging.BatteryPercent)
            .ThenBy(agv => nearestCost(agv.Id) ?? TimeSpan.MaxValue)
            .ThenBy(agv => agv.Id.Value, StringComparer.Ordinal)
            .Select(agv => agv.Id)];

    /// <summary>
    /// 止める先を選ぶ。充電ピンのある待機パネル、一番近い待機パネル、一番近い受け渡しパネルの順。どれも空いていなければ null。
    /// </summary>
    public static PanelId? Choose(ParkingSpots spots, Func<PanelId, bool> isFree, Func<PanelId, TimeSpan?> cost)
    {
        ArgumentNullException.ThrowIfNull(spots);
        return (Nearest(spots.Pins, isFree, cost) ?? Nearest(spots.Standbys, isFree, cost) ?? Nearest(spots.Transfers, isFree, cost))?.Panel;
    }

    private static bool IsCharging(AgvDispatch agv) => agv.Charging.State is ChargingState.GoingToPort or ChargingState.Charging;

    private static bool IsSystemMovedInCorridor(AgvView view, IReadOnlySet<PanelId> corridor) =>
        view.Control is ControlStatus.Auto or ControlStatus.AssignmentPaused
        && view.StopsAt is KnownAgvPosition stopsAt
        && corridor.Contains(stopsAt.Panel);
}
