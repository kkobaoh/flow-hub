using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.InitialData;

// 開発用の初期データの JSON ファイルの形（initial-data.json）。読むためだけの入れ物なので、検証は InitialDataSeeder が行う。

internal sealed class InitialDataFile
{
    public MapData? Map { get; set; }

    public List<AgvTypeData> AgvTypes { get; set; } = [];

    public List<AgvData> Agvs { get; set; } = [];

    public ConsumablesData? Consumables { get; set; }

    /// <summary>ワークの設定（書かなければ、何も入れない）。</summary>
    public WorksData? Works { get; set; }
}

/// <summary>ワークの設定（サイズ、フレームの種類の名前、装置のワークの設定、ローダー、レシピ、形ごとのキャリアの種類）。</summary>
internal sealed class WorksData
{
    public List<string> Sizes { get; set; } = [];

    public List<string> FrameTypes { get; set; } = [];

    /// <summary>装置のワークの設定（装置は consumables.devices にあるもの）。</summary>
    public List<DeviceWorkData> Devices { get; set; } = [];

    public List<LoaderData> Loaders { get; set; } = [];

    public List<RecipeData> Recipes { get; set; } = [];

    /// <summary>ワークの形ごとに、運ぶキャリアの種類（書いた形だけ）。</summary>
    public Dictionary<WorkForm, string> Carriers { get; set; } = [];
}

internal sealed class DeviceWorkData
{
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public WorkForm Input { get; set; }

    public WorkForm Output { get; set; }

    public int Capacity { get; set; }
}

internal sealed class LoaderData
{
    public string SerialNumber { get; set; } = string.Empty;

    public string TransferPanel { get; set; } = string.Empty;

    /// <summary>ローダーの種類。書かなければ、シリアルナンバーの先頭の2文字（形が違えば、書いてもらう）。</summary>
    public string Kind { get; set; } = string.Empty;

    public WorkForm Input { get; set; }

    public WorkForm Output { get; set; }

    public int Capacity { get; set; }
}

internal sealed class RecipeData
{
    public string Id { get; set; } = string.Empty;

    /// <summary>工程ごとに、装置とデバイスデータの名前の組。</summary>
    public List<List<RecipeStepDeviceData>> Steps { get; set; } = [];
}

internal sealed class RecipeStepDeviceData
{
    public string Device { get; set; } = string.Empty;

    public string Data { get; set; } = string.Empty;
}

internal sealed class MapData
{
    /// <summary>パネルの一辺の長さ（mm）。必ず書く。</summary>
    public int? PanelSizeMm { get; set; }

    public List<PanelData> Panels { get; set; } = [];

    public List<ConnectionData> Connections { get; set; } = [];
}

internal sealed class PanelData
{
    public string Id { get; set; } = string.Empty;

    public PanelType Type { get; set; }

    public bool ChargingPin { get; set; }

    /// <summary>キャリアを下ろす角度（特殊消耗品受け渡しパネルだけ）。</summary>
    public int? CarrierLoweringHeading { get; set; }

    /// <summary>格子の列（東へ増える）。必ず書く。</summary>
    public int? Column { get; set; }

    /// <summary>格子の行（南へ増える）。必ず書く。</summary>
    public int? Row { get; set; }

    /// <summary>十字のずれ。省略したら、ずれていない。</summary>
    public CrossOffsetData? CrossOffset { get; set; }

    /// <summary>下にある装置かステーションの外形（受け渡しパネルだけ。省略できる）。</summary>
    public OutlineData? Outline { get; set; }
}

internal sealed class CrossOffsetData
{
    public int EastMm { get; set; }

    public int SouthMm { get; set; }
}

internal sealed class OutlineData
{
    public int XMm { get; set; }

    public int YMm { get; set; }

    public int WidthMm { get; set; }

    public int HeightMm { get; set; }
}

internal sealed class ConnectionData
{
    public string From { get; set; } = string.Empty;

    public string To { get; set; } = string.Empty;

    public int DistanceMm { get; set; }

    public int Heading { get; set; }

    public bool OneWay { get; set; }
}

internal sealed class AgvTypeData
{
    public string Id { get; set; } = string.Empty;

    /// <summary>画面に出す名前。省略したら ID と同じ。</summary>
    public string? Name { get; set; }

    public double ForwardSpeedMmPerSecond { get; set; }

    public double BackwardSpeedMmPerSecond { get; set; }

    public double RotationSpeedDegreesPerSecond { get; set; }

    /// <summary>充電に向かう値。省略したら既定値。</summary>
    public int? GoChargeBelowPercent { get; set; }

    /// <summary>割り当てに戻す値。省略したら既定値。</summary>
    public int? ResumeAtPercent { get; set; }

    /// <summary>特殊消耗品受け渡しパネルを走れるか。省略したら走れない。</summary>
    public bool CanTravelSpecialTransfer { get; set; }
}

internal sealed class AgvData
{
    public string SerialNumber { get; set; } = string.Empty;

    public string Type { get; set; } = string.Empty;

    public string Carrier { get; set; } = string.Empty;
}

internal sealed class ConsumablesData
{
    public List<ProcessTypeData> ProcessTypes { get; set; } = [];

    public List<PlateTypeData> PlateTypes { get; set; } = [];

    /// <summary>消耗品の種類の設定（決めるものだけ）。</summary>
    public List<KindData> Kinds { get; set; } = [];

    public List<VarietyData> Varieties { get; set; } = [];

    public List<DeviceData> Devices { get; set; } = [];

    public List<StationData> Stations { get; set; } = [];

    public List<StockerSettingData> StockerSettings { get; set; } = [];

    public List<ExpectedArrivalData> ExpectedArrivals { get; set; } = [];

    /// <summary>プレートを運ぶキャリアの種類。書かなければ、決めていない。</summary>
    public string? PlateCarrier { get; set; }
}

internal sealed class ProcessTypeData
{
    public string Id { get; set; } = string.Empty;
}

internal sealed class PlateTypeData
{
    public string Id { get; set; } = string.Empty;

    public int Capacity { get; set; }
}

/// <summary>消耗品の種類の設定。プレート搬送なら plate、専用 AGV 搬送なら carrier と capacity を書く。</summary>
internal sealed class KindData
{
    public string Kind { get; set; } = string.Empty;

    public string ProcessType { get; set; } = string.Empty;

    public string? Plate { get; set; }

    public string? Carrier { get; set; }

    public int? Capacity { get; set; }
}

internal sealed class VarietyData
{
    public string Id { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

}

internal sealed class DeviceData
{
    public string SerialNumber { get; set; } = string.Empty;

    /// <summary>装置の種類（どんな加工ができるか）。書かなければ、シリアルナンバーの先頭の2文字（形が違って読めなければ、必ず書く）。</summary>
    public string Kind { get; set; } = string.Empty;

    public string TransferPanel { get; set; } = string.Empty;

    public List<int> SlotsPerStocker { get; set; } = [];

    /// <summary>入れるスロットの優先順位（順位を設定したスロットだけ）。書かなければ、設定しない。</summary>
    public List<SlotRankData> SlotRanks { get; set; } = [];

    /// <summary>プレートの置き場所の枚数。書かなければ 0。</summary>
    public int PlatePlaces { get; set; }
}

internal sealed class SlotRankData
{
    public int Stocker { get; set; }

    public int Slot { get; set; }

    public int Rank { get; set; }
}

internal sealed class StationData
{
    public string SerialNumber { get; set; } = string.Empty;

    public string TransferPanel { get; set; } = string.Empty;

    /// <summary>扱える消耗品の種類の ID（dicingBlade、precutBoard、grinderWheel。1つ以上）。</summary>
    public List<string> Kinds { get; set; } = [];
}

internal sealed class StockerSettingData
{
    public string DeviceSerialNumber { get; set; } = string.Empty;

    public Dictionary<string, int> Counts { get; set; } = [];

    /// <summary>プレートの置き場所ごとの設定（設定する置き場所だけ）。</summary>
    public List<PlatePlaceData> Places { get; set; } = [];
}

internal sealed class PlatePlaceData
{
    public int Place { get; set; }

    public Dictionary<string, int> Counts { get; set; } = [];
}

internal sealed class ExpectedArrivalData
{
    public string Consumable { get; set; } = string.Empty;

    public string Variety { get; set; } = string.Empty;
}
