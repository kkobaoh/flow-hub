using FlowHub.Identity.Domain;
using FlowHub.Identity.Contracts;

namespace FlowHub.Identity.Tests;

public class InitialRoleTests
{
    [Fact]
    public void 初期ロールの権限と無操作時間は権限表に従う()
    {
        var operation = new[] { PermissionName.SystemStart, PermissionName.SystemStop, PermissionName.EmergencyStop, PermissionName.TransportCancel,
            PermissionName.ControlBasic, PermissionName.StockerSetting, PermissionName.ConsumableShip, PermissionName.ConsumableCorrect, PermissionName.Designate, PermissionName.CancelDesignation, PermissionName.WorkDesignate, PermissionName.WorkPriority, PermissionName.WorkCorrect, PermissionName.WorkProcessingRetry };
        string[] maintenance = [.. operation, PermissionName.ControlAdvanced, PermissionName.AlarmClear, PermissionName.PositionReset, PermissionName.ManualMove, PermissionName.ManualStep, PermissionName.ManualCarrier, PermissionName.StockCreate, PermissionName.StockUpdate, PermissionName.StockDelete];

        Assert.Equal(10, InitialRoles.Viewer.Permissions.Count);
        Assert.Equal(TimeSpan.FromDays(7), InitialRoles.Viewer.IdleTimeout);
        Assert.True(InitialRoles.Viewer.IsDefault);
        Assert.True(InitialRoles.Operator.Permissions.SetEquals([.. InitialRoles.Viewer.Permissions, .. operation]));
        Assert.True(InitialRoles.Maintainer.Permissions.SetEquals([.. InitialRoles.Viewer.Permissions, .. maintenance]));
        Assert.True(InitialRoles.Administrator.Permissions.SetEquals([.. InitialRoles.Viewer.Permissions, .. maintenance, PermissionName.AgvAdd, PermissionName.AgvEdit, PermissionName.AgvDelete, PermissionName.AgvAlign, PermissionName.AgvTypeAdd, PermissionName.AgvTypeEdit, PermissionName.AgvTypeDelete, PermissionName.MapValidate, PermissionName.CarrierHeight, PermissionName.MapEdit, PermissionName.MapPublish, PermissionName.ProcessTypeAdd, PermissionName.ProcessTypeDelete, PermissionName.KindEdit, PermissionName.PlateTypeAdd, PermissionName.PlateTypeEdit, PermissionName.PlateTypeDelete, PermissionName.VarietyAdd, PermissionName.VarietyEdit, PermissionName.VarietyDelete, PermissionName.EquipmentAdd, PermissionName.EquipmentEdit, PermissionName.EquipmentDelete, PermissionName.StationAdd, PermissionName.StationEdit, PermissionName.StationDelete, PermissionName.StationSelection, PermissionName.ArrivalAdd, PermissionName.ArrivalRemove, PermissionName.ReplenishmentWaitCancel, PermissionName.WorkSizeAdd, PermissionName.WorkSizeDelete, PermissionName.FrameTypeAdd, PermissionName.FrameTypeDelete, PermissionName.DeviceWorkSettingAdd, PermissionName.DeviceWorkSettingEdit, PermissionName.DeviceWorkSettingDelete, PermissionName.LoaderAdd, PermissionName.LoaderEdit, PermissionName.LoaderDelete, PermissionName.RecipeAdd, PermissionName.RecipeEdit, PermissionName.RecipeDelete, PermissionName.UserAdmin]));
        Assert.Equal(RoleKind.Administrator, InitialRoles.Administrator.Kind);
        Assert.All(new[] { InitialRoles.Operator, InitialRoles.Maintainer, InitialRoles.Administrator }, role =>
        {
            Assert.False(role.IsDefault);
            Assert.Equal(TimeSpan.FromHours(8), role.IdleTimeout);
        });
    }
}
