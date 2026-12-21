using System.Diagnostics.CodeAnalysis;

namespace FlowHub.Equipment.Contracts;

/// <summary>
/// 配車に渡す「受け渡しの相手」（装置、ステーション、ローダー）の参照の書き方。配車にとっては中身のわからない文字列。
/// 書き方は、ここにだけ置く（消耗品の管理とワークの管理が、同じ書き方を使う）。
/// </summary>
public static class TransferPartnerReference
{
    private const string DevicePrefix = "device:";
    private const string StationPrefix = "station:";
    private const string LoaderPrefix = "loader:";

    public static string Of(DeviceSerialNumber device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return DevicePrefix + device.Value;
    }

    public static string Of(StationSerialNumber station)
    {
        ArgumentNullException.ThrowIfNull(station);
        return StationPrefix + station.Value;
    }

    public static string Of(LoaderSerialNumber loader)
    {
        ArgumentNullException.ThrowIfNull(loader);
        return LoaderPrefix + loader.Value;
    }

    /// <summary>受け渡しの相手（装置、ステーション、ローダー）の参照。</summary>
    public static string Of(TransferPartner partner) => partner switch
    {
        DeviceTransferPartner { SerialNumber: var device } => Of(device),
        StationTransferPartner { SerialNumber: var station } => Of(station),
        LoaderTransferPartner { SerialNumber: var loader } => Of(loader),
        null => throw new ArgumentNullException(nameof(partner)),
        _ => throw new ArgumentException($"知らない受け渡しの相手です（{partner}）。", nameof(partner)),
    };

    /// <summary>参照を、受け渡しの相手（装置、ステーション、ローダー）として読む。どれの書き方でもなければ false。</summary>
    public static bool TryParse(string reference, [NotNullWhen(true)] out TransferPartner? partner)
    {
        partner = TryParseDevice(reference, out var device) ? TransferPartner.Device(device)
            : TryParseStation(reference, out var station) ? TransferPartner.Station(station)
            : TryParseLoader(reference, out var loader) ? TransferPartner.Loader(loader)
            : null;
        return partner is not null;
    }

    /// <summary>装置の参照なら、その装置。</summary>
    public static bool TryParseDevice(string reference, [NotNullWhen(true)] out DeviceSerialNumber? device) =>
        TryParse(reference, DevicePrefix, value => new DeviceSerialNumber(value), out device);

    /// <summary>ステーションの参照なら、そのステーション。</summary>
    public static bool TryParseStation(string reference, [NotNullWhen(true)] out StationSerialNumber? station) =>
        TryParse(reference, StationPrefix, value => new StationSerialNumber(value), out station);

    /// <summary>ローダーの参照なら、そのローダー。</summary>
    public static bool TryParseLoader(string reference, [NotNullWhen(true)] out LoaderSerialNumber? loader) =>
        TryParse(reference, LoaderPrefix, value => new LoaderSerialNumber(value), out loader);

    /// <summary>画面に出す名前（シリアルナンバー）。読めない参照は、そのまま返す。</summary>
    public static string DisplayName(string reference) => TryParse(reference, out var partner)
        ? partner switch
        {
            DeviceTransferPartner { SerialNumber: var device } => device.Value,
            StationTransferPartner { SerialNumber: var station } => station.Value,
            LoaderTransferPartner { SerialNumber: var loader } => loader.Value,
            _ => throw new InvalidOperationException($"知らない受け渡しの相手です（{partner}）。"),
        }
        : reference;

    private static bool TryParse<T>(string reference, string prefix, Func<string, T> create, [NotNullWhen(true)] out T? value)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(reference);
        if (reference.StartsWith(prefix, StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(reference[prefix.Length..]))
        {
            value = create(reference[prefix.Length..]);
            return true;
        }

        value = null;
        return false;
    }
}
