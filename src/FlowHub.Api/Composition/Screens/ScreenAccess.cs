using FlowHub.Identity.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>画面が必要とする情報を、現在の閲覧権限で絞ってから送る。初回送信と更新で共用する。</summary>
/// <remarks>
/// 画面に出す項目を権限がなくて隠すときは、「ない」と区別できる隠した印を付ける（AGV の搬送、品種の在庫にある ID。docs/screens.md「共通の認可規則」）。
/// 画面に出さない項目（消耗品の閲覧だけの人へ送る装置の数など、選ぶのに要る分だけを送るもの）には付けない。
/// </remarks>
internal static class ScreenAccess
{
    internal static object? Project(ScreenMessage message, IReadOnlyList<string> permissions)
    {
        bool Can(string permission) => permissions.Contains(permission);
        switch (message.Payload)
        {
            case SystemStatusSnapshot status: return status;
            case HostLinkSnapshot hostLink: return hostLink; // 画面の頭に出す（今のモードと、上位との通信が切れているか）。ログインしていれば、だれにでも送る
            case TransportsSnapshot transports when Can(PermissionName.ViewTransports): return transports;
            case ConsumablesSnapshot consumables when Can(PermissionName.ViewConsumables): return consumables;
            case ContainersSnapshot containers when Can(PermissionName.ViewConsumables): return containers;
            case FleetSnapshot fleet when Can(PermissionName.ViewAgvs): return fleet;
            case WorksSnapshot works when Can(PermissionName.ViewWorks): return works;
            case WorkWatchSnapshot watch when Can(PermissionName.ViewWorks) || Can(PermissionName.ViewMap) || Can(PermissionName.ViewTransports):
                // 装置とローダーの様子は、ワークの画面と地図に出す。待たせている頼みは、搬送の一覧に出す
                return watch with
                {
                    Devices = Can(PermissionName.ViewWorks) || Can(PermissionName.ViewMap) ? watch.Devices : [],
                    Loaders = Can(PermissionName.ViewWorks) || Can(PermissionName.ViewMap) ? watch.Loaders : [],
                    Waiting = Can(PermissionName.ViewTransports) ? watch.Waiting : [],
                    Prepositions = Can(PermissionName.ViewWorks) || Can(PermissionName.ViewMap) ? watch.Prepositions : [], // 先回りで寄せている AGV は、装置の様子と同じ
                };
            case AgvsSnapshot agvs when Can(PermissionName.ViewMap):
                return Can(PermissionName.ViewTransports) ? agvs : agvs with { Agvs = agvs.Agvs.Select(a => a.WithoutTransport()).ToArray() };
            case MapViewSnapshot map when Can(PermissionName.ViewMap) || Can(PermissionName.ViewMapEdit): return map;
            case MapViewSnapshot map when Can(PermissionName.ViewConsumableConfig):
                return map with { Equipment = [], Connections = [], Panels = map.Panels.Where(p => p.Type is "Transfer" or "SpecialTransfer")
                    .Select(p => new PanelView(p.Id, p.Type, false, null, 0, 0, 0, 0)).ToArray() };
            case EquipmentStatusSnapshot equipment when Can(PermissionName.ViewDevices) || Can(PermissionName.ViewStation) || Can(PermissionName.ViewConsumables):
                return equipment with
                {
                    Devices = Can(PermissionName.ViewDevices) ? equipment.Devices : !Can(PermissionName.ViewConsumables) ? [] :
                        equipment.Devices.Select(d => new DeviceStatusView(d.SerialNumber, 0, 0, [], [], [], new(0, 0, 0), [],
                            d.StockerSlots.Where(s => s.Consumable is null).ToArray(), [], d.Panel)).ToArray(),
                    Stations = Can(PermissionName.ViewStation) ? equipment.Stations : !Can(PermissionName.ViewConsumables) ? [] :
                        equipment.Stations.Select(s => new StationStatusView(s.SerialNumber, 0, 0, [], [], s.Panel)).ToArray(),
                };
            case ConfigurationSnapshot config when Can(PermissionName.ViewConsumableConfig):
                return Can(PermissionName.ViewConsumables) ? config : config with { Varieties = config.Varieties.Select(v => v.WithoutStocked()).ToArray() };
            case ConfigurationSnapshot config when Can(PermissionName.ViewMapEdit):
                return config with { LocationsOnly = true, ProcessTypes = [], Varieties = [], Devices = config.Devices.Select(d => d with { Slots = [], Occupied = [], InUse = false }).ToArray(),
                    Stations = config.Stations.Select(s => s with { InUse = false }).ToArray(),
                    WorkSizes = [], FrameTypes = [], DeviceWorkSettings = [], Recipes = [],
                    Loaders = config.Loaders.Select(l => new LoaderWire(l.SerialNumber, l.Panel, l.Kind, null, null, null)).ToArray() };
            case MessagesSnapshot messages:
                return messages with { Messages = messages.Messages.Where(m => Can(m.RequiredPermission ?? PermissionName.UserAdmin)).ToArray() };
            default: return null;
        }
    }
}
