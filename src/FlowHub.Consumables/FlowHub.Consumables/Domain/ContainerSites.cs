using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>
/// 入れ物を運ぶために要る、消耗品の構成の写しを作る（副作用のない計算。消耗品のスタンダード）。運ぶために要る分だけを見る
/// （docs/domain/host-link.md「消耗品のスタンダード」の 1）：
/// ステーションは、そこで扱う消耗品の種類が使うプレートの種類を受ける。装置は、プレートの置き場所が 1 つ以上あれば、登録してあるどの種類も受ける
/// （置き場所の設定の品種は、スタンダードでは使わない）。
/// </summary>
internal static class ContainerSites
{
    public static ContainerSetup Setup(ConsumablesCatalog catalog, PlateCarrier carrier)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(carrier);
        PlateTypeId[] kinds = [.. catalog.PlateTypes.Keys.OrderBy(k => k.Value, StringComparer.Ordinal)];
        var stations = catalog.Stations.Values
            .OrderBy(s => s.Id.Value, StringComparer.Ordinal)
            .Select(s => new ContainerSite(
                ContainerPlace.Station(s.Id),
                s.TransferPanel,
                [.. s.Kinds
                    .Select(kind => catalog.Kinds.TryGetValue(kind, out var settings) ? settings.Carriage : null)
                    .OfType<PlateCarriage>()
                    .Select(plate => plate.Plate)
                    .Where(catalog.PlateTypes.ContainsKey)
                    .Distinct()
                    .OrderBy(k => k.Value, StringComparer.Ordinal)]));
        var devices = catalog.Devices.Values
            .OrderBy(d => d.Id.Value, StringComparer.Ordinal)
            .Select(d => new ContainerSite(ContainerPlace.Device(d.Id), d.TransferPanel, d.PlatePlaces >= 1 ? kinds : []));
        return new ContainerSetup(kinds, carrier, [.. stations, .. devices]);
    }
}
