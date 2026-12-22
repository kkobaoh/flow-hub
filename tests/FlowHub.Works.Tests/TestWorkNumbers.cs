using FlowHub.Works.Contracts;

namespace FlowHub.Works.Tests;

/// <summary>
/// テストで、記録を直に置くワークに付ける、変わらない内部の番号（ID の数字の部分。W-2 なら 2、仮の ID TMP-000001 なら 1001、数字がなければ 999）。
/// 同じテストの中で、ID が違えば番号も違う。
/// </summary>
internal static class TestWorkNumbers
{
    public static WorkNumber Of(WorkId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        var digits = new string([.. id.Value.Where(char.IsAsciiDigit)]);
        var number = digits.Length == 0 ? 999 : long.Parse(digits, System.Globalization.CultureInfo.InvariantCulture);
        return new WorkNumber(id.Value.StartsWith("TMP-", StringComparison.Ordinal) ? 1000 + number : number);
    }
}
