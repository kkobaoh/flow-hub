using FlowHub.Equipment.Contracts;

namespace FlowHub.ToolPlanning.Domain;

/// <summary>
/// ステーションごとの、受け渡しパネルをこれから使う消耗品の搬送（docs/domain/consumables.md「ステーション」の、混んでいるとき）。
/// 受け渡しパネルには1台ずつしか入れないので、多く集まると、待つ AGV がほかのパネルを塞ぐ。
/// </summary>
/// <param name="trips">出してある搬送と、出そうとしている搬送のうち、これからそのステーションで積むか降ろすもの（ステーションと、相手の装置）。</param>
internal sealed class StationTraffic(IEnumerable<(StationSerialNumber Station, DeviceSerialNumber Device)> trips)
{
    /// <summary>ほかの装置のぶんがこの数あれば、混んでいるとする（受け渡し中の1台と、次の1台）。</summary>
    public const int CrowdedTrips = 2;

    private readonly Dictionary<StationSerialNumber, List<DeviceSerialNumber>> _devices =
        trips.GroupBy(t => t.Station).ToDictionary(g => g.Key, g => g.Select(t => t.Device).ToList());

    /// <summary>どのステーションにも、搬送がない。</summary>
    public static StationTraffic None => new([]);

    /// <summary>
    /// その装置から返すには、混んでいるか。その装置自身のぶんは数えない（同じ装置の回収を、同じステーションへまとめて運ぶため）。
    /// </summary>
    public bool IsCrowdedFor(DeviceSerialNumber device, StationSerialNumber station) =>
        _devices.TryGetValue(station, out var devices) && devices.Count(d => d != device) >= CrowdedTrips;

    /// <summary>その装置から、そのステーションへ返すことにした（同じ装置のぶんは、1件に数える）。</summary>
    public void NoteReturn(DeviceSerialNumber device, StationSerialNumber station)
    {
        if (!_devices.TryGetValue(station, out var devices))
        {
            devices = [];
            _devices[station] = devices;
        }

        if (!devices.Contains(device))
        {
            devices.Add(device);
        }
    }
}
