using FlowHub.Identity.Domain;
using FlowHub.Identity.Contracts;

namespace FlowHub.Identity.Tests;

public class InitialRoleTests
{
    [Fact]
    public void 初期ロールの権限と無操作時間は権限表に従う()
    {
        var operation = new[] { Permission.SystemStart, Permission.SystemStop, Permission.EmergencyStop, Permission.TransportCancel,
            Permission.ControlBasic, Permission.StockerSetting, Permission.ConsumableShip, Permission.ConsumableCorrect, Permission.Designate, Permission.CancelDesignation, Permission.WorkDesignate, Permission.WorkPriority, Permission.WorkCorrect, Permission.WorkProcessingRetry };
        Permission[] maintenance = [.. operation, Permission.ControlAdvanced, Permission.AlarmClear, Permission.PositionReset, Permission.ManualMove, Permission.ManualStep, Permission.ManualCarrier, Permission.StockCreate, Permission.StockUpdate, Permission.StockDelete];

        Assert.Equal(10, InitialRoles.Viewer.Permissions.Count);
        Assert.Equal(TimeSpan.FromDays(7), InitialRoles.Viewer.IdleTimeout);
        Assert.True(InitialRoles.Viewer.IsDefault);
        Assert.True(InitialRoles.Operator.Permissions.SetEquals([.. InitialRoles.Viewer.Permissions, .. operation]));
        Assert.True(InitialRoles.Maintainer.Permissions.SetEquals([.. InitialRoles.Viewer.Permissions, .. maintenance]));
        Assert.True(InitialRoles.Administrator.Permissions.SetEquals([.. InitialRoles.Viewer.Permissions, .. maintenance, Permission.AgvAdd, Permission.AgvEdit, Permission.AgvDelete, Permission.AgvAlign, Permission.AgvTypeAdd, Permission.AgvTypeEdit, Permission.AgvTypeDelete, Permission.MapValidate, Permission.CarrierHeight, Permission.MapEdit, Permission.MapPublish, Permission.ProcessTypeAdd, Permission.ProcessTypeDelete, Permission.KindEdit, Permission.PlateTypeAdd, Permission.PlateTypeEdit, Permission.PlateTypeDelete, Permission.VarietyAdd, Permission.VarietyEdit, Permission.VarietyDelete, Permission.EquipmentAdd, Permission.EquipmentEdit, Permission.EquipmentDelete, Permission.StationAdd, Permission.StationEdit, Permission.StationDelete, Permission.StationSelection, Permission.ArrivalAdd, Permission.ArrivalRemove, Permission.ReplenishmentWaitCancel, Permission.WorkSizeAdd, Permission.WorkSizeDelete, Permission.FrameTypeAdd, Permission.FrameTypeDelete, Permission.DeviceWorkSettingAdd, Permission.DeviceWorkSettingEdit, Permission.DeviceWorkSettingDelete, Permission.LoaderAdd, Permission.LoaderEdit, Permission.LoaderDelete, Permission.RecipeAdd, Permission.RecipeEdit, Permission.RecipeDelete, Permission.UserAdmin]));
        Assert.Equal(RoleKind.Administrator, InitialRoles.Administrator.Kind);
        Assert.All(new[] { InitialRoles.Operator, InitialRoles.Maintainer, InitialRoles.Administrator }, role =>
        {
            Assert.False(role.IsDefault);
            Assert.Equal(TimeSpan.FromHours(8), role.IdleTimeout);
        });
    }
}
