namespace FlowHub.Equipment.Contracts;

/// <summary>
/// シリアルナンバーの決まった形（大文字のアルファベット2文字と数字4桁。例：DR0001）。先頭の2文字を、装置とローダーの種類の既定の値にする
/// （docs/domain/works.md「シリアルナンバー（装置、ステーション、ローダー、AGV）」）。
/// </summary>
internal static class StandardSerialNumber
{
    private const int PrefixLength = 2;
    private const int DigitCount = 4;

    /// <summary>決まった形なら、先頭の2文字を取り出す。形が違えば false。</summary>
    public static bool TryReadPrefix(string serialNumber, out string prefix)
    {
        var standard = serialNumber.Length == PrefixLength + DigitCount
            && !serialNumber.AsSpan(0, PrefixLength).ContainsAnyExceptInRange('A', 'Z')
            && !serialNumber.AsSpan(PrefixLength).ContainsAnyExceptInRange('0', '9');
        prefix = standard ? serialNumber[..PrefixLength] : string.Empty;
        return standard;
    }
}
