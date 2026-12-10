namespace FlowHub.Identity.Contracts;

/// <summary>
/// パーミッションの名前（ロールに付ける、操作や閲覧の許可。docs/screens.md「権限」）。
/// 組み立て（HTTP の窓口、画面のメッセージの見せる相手）は、文字で直に書かず、この定数を使う（打ち間違いを、コンパイルで見つけるため）。
/// パーミッションを足すときは、ここと、パーミッションの一覧（Domain の Permission）の両方に足す（そろっていることは、テストで確かめる）。
/// </summary>
public static class PermissionName
{
    public const string ViewMap = "viewMap";
    public const string ViewTransports = "viewTransports";
    public const string ViewDevices = "viewDevices";
    public const string ViewStation = "viewStation";
    public const string ViewConsumables = "viewConsumables";
    public const string ViewMapEdit = "viewMapEdit";
    public const string ViewAgvs = "viewAgvs";
    public const string ViewConsumableConfig = "viewConsumableConfig";
    public const string ViewUsers = "viewUsers";
    public const string ViewWorks = "viewWorks";
    public const string SystemStart = "systemStart";
    public const string SystemStop = "systemStop";
    public const string EmergencyStop = "emergencyStop";
    public const string TransportCancel = "transportCancel";
    public const string ControlBasic = "controlBasic";
    public const string StockerSetting = "stockerSetting";
    public const string ConsumableShip = "consumableShip";
    public const string ConsumableCorrect = "consumableCorrect";
    public const string Designate = "designate";
    public const string CancelDesignation = "cancelDesignation";
    public const string WorkDesignate = "workDesignate";
    public const string WorkPriority = "workPriority";
    public const string WorkCorrect = "workCorrect";
    public const string WorkProcessingRetry = "workProcessingRetry";
    public const string ControlAdvanced = "controlAdvanced";
    public const string AlarmClear = "alarmClear";
    public const string PositionReset = "positionReset";
    public const string ManualMove = "manualMove";
    public const string ManualStep = "manualStep";
    public const string ManualCarrier = "manualCarrier";
    public const string StockCreate = "stockCreate";
    public const string StockUpdate = "stockUpdate";
    public const string StockDelete = "stockDelete";
    public const string AgvAdd = "agvAdd";
    public const string AgvEdit = "agvEdit";
    public const string AgvDelete = "agvDelete";
    public const string AgvAlign = "agvAlign";
    public const string AgvTypeAdd = "agvTypeAdd";
    public const string AgvTypeEdit = "agvTypeEdit";
    public const string AgvTypeDelete = "agvTypeDelete";
    public const string MapValidate = "mapValidate";
    public const string CarrierHeight = "carrierHeight";
    public const string MapEdit = "mapEdit";
    public const string MapPublish = "mapPublish";
    public const string ProcessTypeAdd = "processTypeAdd";
    public const string ProcessTypeDelete = "processTypeDelete";
    public const string KindEdit = "kindEdit";
    public const string PlateTypeAdd = "plateTypeAdd";
    public const string PlateTypeEdit = "plateTypeEdit";
    public const string PlateTypeDelete = "plateTypeDelete";
    public const string VarietyAdd = "varietyAdd";
    public const string VarietyEdit = "varietyEdit";
    public const string VarietyDelete = "varietyDelete";
    public const string EquipmentAdd = "equipmentAdd";
    public const string EquipmentEdit = "equipmentEdit";
    public const string EquipmentDelete = "equipmentDelete";
    public const string StationAdd = "stationAdd";
    public const string StationEdit = "stationEdit";
    public const string StationDelete = "stationDelete";
    public const string StationSelection = "stationSelection";
    public const string ArrivalAdd = "arrivalAdd";
    public const string ArrivalRemove = "arrivalRemove";
    public const string ReplenishmentWaitCancel = "replenishmentWaitCancel";
    public const string WorkSizeAdd = "workSizeAdd";
    public const string WorkSizeDelete = "workSizeDelete";
    public const string FrameTypeAdd = "frameTypeAdd";
    public const string FrameTypeDelete = "frameTypeDelete";
    public const string DeviceWorkSettingAdd = "deviceWorkSettingAdd";
    public const string DeviceWorkSettingEdit = "deviceWorkSettingEdit";
    public const string DeviceWorkSettingDelete = "deviceWorkSettingDelete";
    public const string LoaderAdd = "loaderAdd";
    public const string LoaderEdit = "loaderEdit";
    public const string LoaderDelete = "loaderDelete";
    public const string RecipeAdd = "recipeAdd";
    public const string RecipeEdit = "recipeEdit";
    public const string RecipeDelete = "recipeDelete";
    public const string UserAdmin = "userAdmin";

    /// <summary>すべての名前。</summary>
    public static IReadOnlyList<string> All { get; } =
    [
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
    ];
}