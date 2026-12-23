using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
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
            && view.CarrierRaised
            && Active is null
            && MayTakeNewTransport(view);

        return new AgvCandidate(
            Id,
            position,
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
                && MayTakeNewTransport(view), // 付け替えも、新しい搬送の割り当て
        };
    }

    /// <summary>新しい搬送を割り当ててよい AGV か（空いているか、付け替えてよい段階かは、呼ぶ側で確かめる）。</summary>
    private bool MayTakeNewTransport(AgvView view) =>
        view.Control == ControlStatus.Auto
        && Charging.State == ChargingState.Normal
        && Charging.BatteryPercent is not null // 充電残量がわからない AGV には、割り当てない（基本の原則2）
        && !view.ContactMaybeLost; // 通信が切れているおそれのある AGV には、新しい搬送を割り当てない（docs/domain/traffic.md「AGV との通信」）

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
