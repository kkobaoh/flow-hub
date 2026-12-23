namespace FlowHub.Api.Composition;

/// <summary>
/// 画面の時刻を出す時間帯（サーバーの地域の時刻。docs/screens.md「時刻」）を、ブラウザーが読める名前にする。
/// </summary>
internal static class ScreenTimeZone
{
    /// <summary>
    /// 時間帯の IANA の名前（<c>Asia/Tokyo</c> など。Windows の名前は置き換える）。名前がない時間帯なら、今の時差（<c>+09:00</c> の形）。
    /// </summary>
    public static string NameOf(TimeZoneInfo zone, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(zone);
        if (zone.HasIanaId)
        {
            return zone.Id;
        }

        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(zone.Id, out var iana))
        {
            return iana;
        }

        var offset = zone.GetUtcOffset(now);
        return $"{(offset < TimeSpan.Zero ? '-' : '+')}{offset:hh\\:mm}";
    }
}
