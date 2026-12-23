namespace FlowHub.Api.Composition;

/// <summary>サーバーの地域（画面が、どの端末でもサーバーの地域の時刻で出すために使う。docs/screens.md「時刻の出し方」）。</summary>
internal static class ServerRegion
{
    /// <summary>
    /// 時差の IANA の名前（例：Asia/Tokyo。ブラウザーが読める名前）。Windows の名前（例：Tokyo Standard Time）は変える。
    /// 変えられなければ null（画面は、見ている端末の時差で出す）。
    /// </summary>
    public static string? IanaNameOf(TimeZoneInfo timeZone)
    {
        ArgumentNullException.ThrowIfNull(timeZone);
        return timeZone.HasIanaId ? timeZone.Id
            : TimeZoneInfo.TryConvertWindowsIdToIanaId(timeZone.Id, out var name) ? name
            : null;
    }
}
