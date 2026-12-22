using System.Diagnostics.CodeAnalysis;
using FlowHub.Dispatching.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Domain;

/// <summary>
/// 配車が動かす AGV の台帳。登録した AGV ごとの <see cref="AgvDispatch"/> と、取りやめでものを積んだまま止まっている AGV を持つ。
/// </summary>
/// <remarks>ロックは持たない。呼び出す側（配車の窓口）が、ロックの中で使う。</remarks>
internal sealed class AgvLedger
{
    private readonly Dictionary<AgvSerialNumber, AgvDispatch> _agvs = [];

    /// <summary>
    /// そのものを積んだ搬送と、積んだまま止まっている AGV（取りやめで積んだまま止まった、一部だけ降ろして完了した）。
    /// 積んでいない AGV と、外した AGV を指す覚えは残さない。
    /// </summary>
    private readonly Dictionary<TransportId, AgvSerialNumber> _cargoHolders = [];

    /// <summary>登録した AGV（登録した順）。</summary>
    public IReadOnlyCollection<AgvDispatch> All => _agvs.Values;

    /// <summary>搬送を割り当てている AGV（中断したものも含む。登録した順）。</summary>
    public IEnumerable<AgvDispatch> Assigned => _agvs.Values.Where(agv => agv.Active is not null);

    /// <summary>AGV を登録する。</summary>
    /// <exception cref="InvalidOperationException">すでに登録されているとき。</exception>
    public void Register(AgvDispatch agv)
    {
        ArgumentNullException.ThrowIfNull(agv);
        if (!_agvs.TryAdd(agv.Id, agv))
        {
            throw new InvalidOperationException($"{agv.Id} はすでに登録されています。");
        }
    }

    /// <summary>
    /// AGV を台帳から外す。搬送を割り当てているか、取りやめでものを積んだまま止まっていれば、外さない。
    /// </summary>
    public AgvRemovalResult Unregister(AgvSerialNumber id)
    {
        if (!_agvs.TryGetValue(id, out var agv))
        {
            return AgvRemovalResult.NotFound;
        }

        if (agv.Active is not null)
        {
            return AgvRemovalResult.HasTransport;
        }

        if (agv.Loaded)
        {
            return AgvRemovalResult.Loaded;
        }

        _agvs.Remove(id);
        ForgetCargoOf(id); // 外した AGV を指す覚えを残さない
        return AgvRemovalResult.Unregistered;
    }

    /// <summary>登録した AGV。</summary>
    /// <exception cref="InvalidOperationException">登録されていないとき。</exception>
    public AgvDispatch Get(AgvSerialNumber id) =>
        _agvs.TryGetValue(id, out var agv) ? agv : throw new InvalidOperationException($"{id} は登録されていません。");

    /// <summary>登録した AGV を探す。</summary>
    public bool TryGet(AgvSerialNumber id, [MaybeNullWhen(false)] out AgvDispatch agv) => _agvs.TryGetValue(id, out agv);

    /// <summary>その搬送を割り当てている AGV。なければ null。</summary>
    public AgvDispatch? HolderOf(TransportId transport) => _agvs.Values.FirstOrDefault(agv => agv.Active?.Id == transport);

    /// <summary>ほかの AGV が、その充電ポートへ向かっているか。</summary>
    public bool IsPortTargetedByOther(AgvSerialNumber id, PanelId port) =>
        _agvs.Any(other => other.Key != id && other.Value.Charging.State == ChargingState.GoingToPort && other.Value.Charging.Port == port);

    /// <summary>
    /// AGV が搬送を終えた（完了した、取りやめた）。まだ積んでいれば（取りやめで積んだまま止まった、一部だけ降ろして完了した）、
    /// 積んだまま止まった AGV として、そのものを積んだ搬送で覚える。積んでいなければ、その AGV を指す覚えをすべて消す
    /// （積んでいない AGV を、積んだまま止まった AGV として運び出す搬送の相手にしないため）。
    /// </summary>
    /// <param name="loadedBy">そのものを積んだ搬送（AGV 自身が搬送元の搬送なら、最初に積んだ搬送。そうでなければ、終えた搬送）。</param>
    /// <param name="stillLoaded">まだものを積んだままか。</param>
    /// <exception cref="InvalidOperationException">登録されていない AGV のとき。</exception>
    public void FinishTransport(AgvSerialNumber id, TransportId loadedBy, bool stillLoaded)
    {
        ArgumentNullException.ThrowIfNull(loadedBy);
        Get(id).FinishTransport(stillLoaded);
        if (stillLoaded)
        {
            _cargoHolders[loadedBy] = id;
        }
        else
        {
            ForgetCargoOf(id);
        }
    }

    /// <summary>その AGV を指す、積んだまま止まった覚えをすべて消す。</summary>
    private void ForgetCargoOf(AgvSerialNumber id)
    {
        foreach (var loadedBy in _cargoHolders.Where(pair => pair.Value == id).Select(pair => pair.Key).ToArray())
        {
            _cargoHolders.Remove(loadedBy);
        }
    }

    /// <summary>取りやめでものを積んだまま止まった AGV を、そのものを積んだ搬送で覚える。</summary>
    public void RememberCargo(TransportId loadedBy, AgvSerialNumber agv) => _cargoHolders[loadedBy] = agv;

    /// <summary>積んだまま止まっていたものを降ろしたので、忘れる。</summary>
    public void ForgetCargo(TransportId loadedBy) => _cargoHolders.Remove(loadedBy);

    /// <summary>
    /// AGV 自身が搬送元の頼みで、その AGV が、まだそのものを積んだまま止まっているか（そのものを積んだ搬送の覚えがその AGV を指し、積んでいる）。
    /// AGV 自身が搬送元でない頼みは false。
    /// </summary>
    public bool StillHolds(TransportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request is { FromAgv: { } agv, LoadedBy: { } loadedBy }
            && _cargoHolders.TryGetValue(loadedBy, out var holder) && holder == agv
            && _agvs.TryGetValue(agv, out var dispatch) && dispatch.Loaded;
    }

    /// <summary>そのものを積んだ搬送から、積んだまま止まっている AGV を探す。</summary>
    public bool TryGetCargoHolder(TransportId loadedBy, [MaybeNullWhen(false)] out AgvSerialNumber holder) =>
        _cargoHolders.TryGetValue(loadedBy, out holder);
}
