using System.Collections.Frozen;
using FlowHub.Identity.Contracts;

namespace FlowHub.Identity.Domain;

internal enum Permission
{
    ViewMap,
    ViewTransports,
    ViewDevices,
    ViewStation,
    ViewConsumables,
    ViewMapEdit,
    ViewAgvs,
    ViewConsumableConfig,
    ViewUsers,
    ViewWorks,
    SystemStart,
    SystemStop,
    EmergencyStop,
    TransportCancel,
    ControlBasic,
    StockerSetting,
    ConsumableShip,
    ConsumableCorrect,
    Designate,
    CancelDesignation,
    WorkDesignate,
    WorkPriority,
    WorkCorrect,
    WorkProcessingRetry,
    ControlAdvanced,
    AlarmClear,
    PositionReset,
    ManualMove,
    ManualStep,
    ManualCarrier,
    StockCreate,
    StockUpdate,
    StockDelete,
    AgvAdd,
    AgvEdit,
    AgvDelete,
    AgvAlign,
    AgvTypeAdd,
    AgvTypeEdit,
    AgvTypeDelete,
    MapValidate,
    CarrierHeight,
    MapEdit,
    MapPublish,
    ProcessTypeAdd,
    ProcessTypeDelete,
    KindEdit,
    PlateTypeAdd,
    PlateTypeEdit,
    PlateTypeDelete,
    VarietyAdd,
    VarietyEdit,
    VarietyDelete,
    EquipmentAdd,
    EquipmentEdit,
    EquipmentDelete,
    StationAdd,
    StationEdit,
    StationDelete,
    StationSelection,
    ArrivalAdd,
    ArrivalRemove,
    ReplenishmentWaitCancel,
    WorkSizeAdd,
    WorkSizeDelete,
    FrameTypeAdd,
    FrameTypeDelete,
    DeviceWorkSettingAdd,
    DeviceWorkSettingEdit,
    DeviceWorkSettingDelete,
    LoaderAdd,
    LoaderEdit,
    LoaderDelete,
    RecipeAdd,
    RecipeEdit,
    RecipeDelete,
    UserAdmin,
}

internal static class InitialRoles
{
    internal sealed record Definition(string Id, string Name, RoleKind Kind, bool IsDefault, TimeSpan IdleTimeout, FrozenSet<Permission> Permissions);

    internal static Definition Viewer { get; } = new("viewer", "閲覧のみ", RoleKind.Editable, true,
        TimeSpan.FromDays(7), Permissions(Permission.ViewMap, Permission.ViewTransports, Permission.ViewDevices, Permission.ViewStation, Permission.ViewConsumables, Permission.ViewMapEdit, Permission.ViewAgvs, Permission.ViewConsumableConfig, Permission.ViewUsers, Permission.ViewWorks));

    internal static Definition Operator { get; } = new("operator", "運用", RoleKind.Editable, false, TimeSpan.FromHours(8),
        Permissions([.. Viewer.Permissions, Permission.SystemStart, Permission.SystemStop, Permission.EmergencyStop, Permission.TransportCancel,
            Permission.ControlBasic, Permission.StockerSetting, Permission.ConsumableShip, Permission.ConsumableCorrect, Permission.Designate, Permission.CancelDesignation, Permission.WorkDesignate, Permission.WorkPriority, Permission.WorkCorrect, Permission.WorkProcessingRetry]));

    internal static Definition Maintainer { get; } = new("maintainer", "保守", RoleKind.Editable, false, TimeSpan.FromHours(8),
        Permissions([.. Operator.Permissions, Permission.ControlAdvanced, Permission.AlarmClear, Permission.PositionReset,
            Permission.ManualMove, Permission.ManualStep, Permission.ManualCarrier, Permission.StockCreate, Permission.StockUpdate, Permission.StockDelete]));

    internal static Definition Administrator { get; } = new("admin", "管理者", RoleKind.Administrator, false, TimeSpan.FromHours(8),
        Permissions([.. Maintainer.Permissions, Permission.AgvAdd, Permission.AgvEdit, Permission.AgvDelete, Permission.AgvAlign, Permission.AgvTypeAdd, Permission.AgvTypeEdit, Permission.AgvTypeDelete, Permission.MapValidate, Permission.CarrierHeight, Permission.MapEdit, Permission.MapPublish, Permission.ProcessTypeAdd, Permission.ProcessTypeDelete, Permission.KindEdit, Permission.PlateTypeAdd, Permission.PlateTypeEdit, Permission.PlateTypeDelete, Permission.VarietyAdd, Permission.VarietyEdit, Permission.VarietyDelete, Permission.EquipmentAdd, Permission.EquipmentEdit, Permission.EquipmentDelete, Permission.StationAdd, Permission.StationEdit, Permission.StationDelete, Permission.StationSelection, Permission.ArrivalAdd, Permission.ArrivalRemove, Permission.ReplenishmentWaitCancel, Permission.WorkSizeAdd, Permission.WorkSizeDelete, Permission.FrameTypeAdd, Permission.FrameTypeDelete, Permission.DeviceWorkSettingAdd, Permission.DeviceWorkSettingEdit, Permission.DeviceWorkSettingDelete, Permission.LoaderAdd, Permission.LoaderEdit, Permission.LoaderDelete, Permission.RecipeAdd, Permission.RecipeEdit, Permission.RecipeDelete, Permission.UserAdmin]));

    private static FrozenSet<Permission> Permissions(params Permission[] permissions) => permissions.ToFrozenSet();
}
