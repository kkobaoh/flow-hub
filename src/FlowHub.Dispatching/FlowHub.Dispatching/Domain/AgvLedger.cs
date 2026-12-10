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

    /// <summary>積み込んだあとに取りやめた搬送と、そのものを積んだまま止まっている AGV。</summary>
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

    /// <summary>取りやめでものを積んだまま止まった AGV を、そのものを積んだ搬送で覚える。</summary>
    public void RememberCargo(TransportId loadedBy, AgvSerialNumber agv) => _cargoHolders[loadedBy] = agv;

    /// <summary>積んだまま止まっていたものを降ろしたので、忘れる。</summary>
    public void ForgetCargo(TransportId loadedBy) => _cargoHolders.Remove(loadedBy);

    /// <summary>そのものを積んだ搬送から、積んだまま止まっている AGV を探す。</summary>
    public bool TryGetCargoHolder(TransportId loadedBy, [MaybeNullWhen(false)] out AgvSerialNumber holder) =>
        _cargoHolders.TryGetValue(loadedBy, out holder);
}
