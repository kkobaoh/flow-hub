using FlowHub.Map.Contracts;

namespace FlowHub.Tests.Shared;

/// <summary>ランダムなマップを、本物のマップの型にする（マップを参照するテストだけが取り込む）。</summary>
internal static class RandomMapSnapshots
{
    /// <param name="isStandby">行き止まりのパネルを、待機パネルにするか（しなければ、受け渡しパネル）。</param>
    public static MapSnapshotResult ToSnapshot(this RandomMap map, Func<string, bool>? isStandby = null) => MapSnapshot.Create(
        map.Panels.Select(panel => ToPanel(panel, isStandby?.Invoke(panel.Id) ?? false)),
        map.Lines.Select(line => new Connection(new PanelId(line.From), new PanelId(line.To), line.DistanceMm, new Heading(line.Heading), line.OneWay)),
        new MapValidationOptions { RequireConnected = true });

    private static Panel ToPanel(RandomPanel panel, bool standby) => panel.Kind switch
    {
        RandomPanelKind.Normal => new Panel(new PanelId(panel.Id), PanelType.Normal, HasChargingPin: false),
        RandomPanelKind.DeadEnd => new Panel(new PanelId(panel.Id), standby ? PanelType.Standby : PanelType.Transfer, HasChargingPin: false),
        RandomPanelKind.SpecialTransfer => new Panel(new PanelId(panel.Id), PanelType.SpecialTransfer, HasChargingPin: false)
        {
            CarrierLoweringHeading = LoweringHeading.At(new Heading(0)),
        },
        _ => throw new ArgumentOutOfRangeException(nameof(panel), panel.Kind, "知らない種類です。"),
    };
}
