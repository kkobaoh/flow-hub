namespace FlowHub.Api.Composition.Screens;

/// <summary>画面が必要とする情報を、現在の閲覧権限で絞ってから送る。初回送信と更新で共用する。</summary>
internal static class ScreenAccess
{
    internal static object? Project(ScreenMessage message, IReadOnlyList<string> permissions)
    {
        bool Can(string permission) => permissions.Contains(permission);
        switch (message.Payload)
        {
            case SystemStatusSnapshot status: return status;
            case TransportsSnapshot transports when Can("viewTransports"): return transports;
            case ConsumablesSnapshot consumables when Can("viewConsumables"): return consumables;
            case FleetSnapshot fleet when Can("viewAgvs"): return fleet;
            case WorksSnapshot works when Can("viewWorks"): return works;
            case AgvsSnapshot agvs when Can("viewMap"):
                return Can("viewTransports") ? agvs : agvs with { Agvs = agvs.Agvs.Select(a => a with { Transport = null }).ToArray() };
            case MapViewSnapshot map when Can("viewMap") || Can("viewMapEdit"): return map;
            case MapViewSnapshot map when Can("viewConsumableConfig"):
                return map with { Equipment = [], Connections = [], Panels = map.Panels.Where(p => p.Type is "Transfer" or "SpecialTransfer")
                    .Select(p => new PanelView(p.Id, p.Type, false, null, 0, 0, 0, 0)).ToArray() };
            case EquipmentStatusSnapshot equipment when Can("viewDevices") || Can("viewStation") || Can("viewConsumables"):
                return equipment with
                {
                    Devices = Can("viewDevices") ? equipment.Devices : !Can("viewConsumables") ? [] :
                        equipment.Devices.Select(d => new DeviceStatusView(d.SerialNumber, 0, 0, [], [], [], new(0, 0, 0), [],
                            d.StockerSlots.Where(s => s.Consumable is null).ToArray(), [], d.Panel)).ToArray(),
                    Stations = Can("viewStation") ? equipment.Stations : !Can("viewConsumables") ? [] :
                        equipment.Stations.Select(s => new StationStatusView(s.SerialNumber, 0, 0, [], [], s.Panel)).ToArray(),
                };
            case ConfigurationSnapshot config when Can("viewConsumableConfig"):
                return Can("viewConsumables") ? config : config with { Varieties = config.Varieties.Select(v => v with { Stocked = [] }).ToArray() };
            case ConfigurationSnapshot config when Can("viewMapEdit"):
                return config with { LocationsOnly = true, ProcessTypes = [], Varieties = [], Devices = config.Devices.Select(d => d with { Slots = [], Occupied = [], InUse = false }).ToArray(),
                    Stations = config.Stations.Select(s => s with { InUse = false }).ToArray(),
                    WorkSizes = [], FrameTypes = [], DeviceWorkSettings = [], Recipes = [],
                    Loaders = config.Loaders.Select(l => new LoaderWire(l.SerialNumber, l.Panel, null, null, null)).ToArray() };
            case MessagesSnapshot messages:
                return messages with { Messages = messages.Messages.Where(m => Can(m.RequiredPermission ?? "userAdmin")).ToArray() };
            default: return null;
        }
    }
}
