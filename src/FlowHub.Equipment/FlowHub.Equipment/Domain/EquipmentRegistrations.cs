using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Equipment.Domain;

/// <summary>受け渡す相手の登録のまとまり（どちらも、シリアルナンバーの順）。</summary>
internal sealed record EquipmentRegistrations(IReadOnlyList<DeviceRegistration> Devices, IReadOnlyList<StationRegistration> Stations)
{
    /// <summary>ローダー（シリアルナンバーの順）。</summary>
    public IReadOnlyList<LoaderRegistration> Loaders { get; init; } = [];

    /// <summary>装置を使っている相手（DB には残さない。相手が起動のたびに付け直す）。</summary>
    public IReadOnlyDictionary<DeviceSerialNumber, IReadOnlySet<EquipmentHolder>> Holders { get; init; } = new Dictionary<DeviceSerialNumber, IReadOnlySet<EquipmentHolder>>();

    /// <summary>使っている相手ごとの、同じ種類でなければならない装置の組（DB には残さない）。</summary>
    public IReadOnlyDictionary<EquipmentHolder, IReadOnlyList<DeviceKindGroup>> KindGroups { get; init; } = new Dictionary<EquipmentHolder, IReadOnlyList<DeviceKindGroup>>();

    /// <summary>その装置の種類をそう変えたら、ほかの装置と種類がずれる組の名前（名前の順）。</summary>
    public IReadOnlyList<string> KindConflicts(DeviceSerialNumber device, DeviceKind kind) =>
        [.. KindGroups.Values.SelectMany(g => g)
            .Where(g => g.Devices.Contains(device)
                && g.Devices.Any(other => other != device && Devices.FirstOrDefault(d => d.SerialNumber == other) is { } registered && registered.Kind != kind))
            .Select(g => g.Label)
            .Distinct()
            .Order(StringComparer.Ordinal)];

    public IReadOnlySet<EquipmentHolder> HoldersOf(DeviceSerialNumber device) =>
        Holders.TryGetValue(device, out var holders) ? holders : new HashSet<EquipmentHolder>();

    public EquipmentRegistrations WithHolders(DeviceSerialNumber device, IReadOnlySet<EquipmentHolder> holders)
    {
        var next = Holders.Where(pair => pair.Key != device).ToDictionary(pair => pair.Key, pair => pair.Value);
        if (holders.Count > 0)
        {
            next[device] = holders;
        }

        return this with { Holders = next };
    }

    public static EquipmentRegistrations Empty { get; } = new([], []);

    /// <summary>
    /// 受け渡しパネルを使えるか：使えるパネルで、ほかの装置もステーションもローダーも使っていない（<paramref name="self"/> 自身は除く）。
    /// </summary>
    public bool IsPanelFree(PanelId panel, object self, IReadOnlySet<PanelId> availablePanels) =>
        availablePanels.Contains(panel)
        && !Devices.Any(d => !Equals(d.SerialNumber, self) && d.TransferPanel == panel)
        && !Stations.Any(s => !Equals(s.SerialNumber, self) && s.TransferPanel == panel)
        && !Loaders.Any(l => !Equals(l.SerialNumber, self) && l.TransferPanel == panel);

    public EquipmentRegistrations Sorted() => this with
    {
        Devices = [.. Devices.OrderBy(d => d.SerialNumber.Value, StringComparer.Ordinal)],
        Stations = [.. Stations.OrderBy(s => s.SerialNumber.Value, StringComparer.Ordinal)],
        Loaders = [.. Loaders.OrderBy(l => l.SerialNumber.Value, StringComparer.Ordinal)],
    };
}
