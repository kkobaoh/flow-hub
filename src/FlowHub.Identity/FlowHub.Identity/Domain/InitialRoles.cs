using System.Collections.Frozen;
using FlowHub.Identity.Contracts;

namespace FlowHub.Identity.Domain;

internal static class InitialRoles
{
    internal sealed record Definition(string Id, string Name, RoleKind Kind, bool IsDefault, TimeSpan IdleTimeout, FrozenSet<string> Permissions);

    internal static Definition Viewer { get; } = new("viewer", "閲覧のみ", RoleKind.Editable, true,
        TimeSpan.FromDays(7), Permissions(PermissionName.ViewMap, PermissionName.ViewTransports, PermissionName.ViewDevices, PermissionName.ViewStation, PermissionName.ViewConsumables, PermissionName.ViewMapEdit, PermissionName.ViewAgvs, PermissionName.ViewConsumableConfig, PermissionName.ViewUsers, PermissionName.ViewWorks));

    internal static Definition Operator { get; } = new("operator", "運用", RoleKind.Editable, false, TimeSpan.FromHours(8),
        Permissions([.. Viewer.Permissions, PermissionName.SystemStart, PermissionName.SystemStop, PermissionName.EmergencyStop, PermissionName.TransportCancel,
            PermissionName.ControlBasic, PermissionName.StockerSetting, PermissionName.ConsumableShip, PermissionName.ConsumableCorrect, PermissionName.Designate, PermissionName.CancelDesignation, PermissionName.WorkDesignate, PermissionName.WorkPriority, PermissionName.WorkCorrect, PermissionName.WorkProcessingRetry]));

    internal static Definition Maintainer { get; } = new("maintainer", "保守", RoleKind.Editable, false, TimeSpan.FromHours(8),
        Permissions([.. Operator.Permissions, PermissionName.ControlAdvanced, PermissionName.AlarmClear, PermissionName.PositionReset,
            PermissionName.ManualMove, PermissionName.ManualStep, PermissionName.ManualCarrier, PermissionName.StockCreate, PermissionName.StockUpdate, PermissionName.StockDelete]));

    internal static Definition Administrator { get; } = new("admin", "管理者", RoleKind.Administrator, false, TimeSpan.FromHours(8),
        Permissions([.. Maintainer.Permissions, PermissionName.AgvAdd, PermissionName.AgvEdit, PermissionName.AgvDelete, PermissionName.AgvAlign, PermissionName.AgvTypeAdd, PermissionName.AgvTypeEdit, PermissionName.AgvTypeDelete, PermissionName.MapValidate, PermissionName.CarrierHeight, PermissionName.MapEdit, PermissionName.MapPublish, PermissionName.ProcessTypeAdd, PermissionName.ProcessTypeDelete, PermissionName.KindEdit, PermissionName.PlateTypeAdd, PermissionName.PlateTypeEdit, PermissionName.PlateTypeDelete, PermissionName.VarietyAdd, PermissionName.VarietyEdit, PermissionName.VarietyDelete, PermissionName.EquipmentAdd, PermissionName.EquipmentEdit, PermissionName.EquipmentDelete, PermissionName.StationAdd, PermissionName.StationEdit, PermissionName.StationDelete, PermissionName.StationSelection, PermissionName.ArrivalAdd, PermissionName.ArrivalRemove, PermissionName.ReplenishmentWaitCancel, PermissionName.WorkSizeAdd, PermissionName.WorkSizeDelete, PermissionName.FrameTypeAdd, PermissionName.FrameTypeDelete, PermissionName.DeviceWorkSettingAdd, PermissionName.DeviceWorkSettingEdit, PermissionName.DeviceWorkSettingDelete, PermissionName.LoaderAdd, PermissionName.LoaderEdit, PermissionName.LoaderDelete, PermissionName.RecipeAdd, PermissionName.RecipeEdit, PermissionName.RecipeDelete, PermissionName.UserAdmin]));

    private static FrozenSet<string> Permissions(params string[] permissions) => permissions.ToFrozenSet(StringComparer.Ordinal);
}
