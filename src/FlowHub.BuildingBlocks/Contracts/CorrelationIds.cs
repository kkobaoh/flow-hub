using System.Globalization;

namespace FlowHub.BuildingBlocks.Contracts;

/// <summary>
/// 一連の流れの ID（<see cref="EventMetadata.CorrelationId"/>）の書き方。「流れの名前:鍵:鍵…」の形を、ここにだけ置く。
/// 流れの名前（transport、work など）は、使う側のコンテキストが決める（ここにドメインの概念を入れない）。
/// </summary>
public static class CorrelationIds
{
    private const char Separator = ':';

    /// <summary>流れの名前と鍵（1つ以上）から、相関 ID を作る。鍵は、不変のカルチャで文字にする。</summary>
    /// <exception cref="ArgumentException">流れの名前が空かコロンを含むとき、鍵がないか空のとき。</exception>
    public static string Of(string flow, params ReadOnlySpan<object> keys)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(flow);
        if (flow.Contains(Separator, StringComparison.Ordinal))
        {
            throw new ArgumentException($"流れの名前に「{Separator}」は使えません（{flow}）。", nameof(flow));
        }

        if (keys.IsEmpty)
        {
            throw new ArgumentException("相関 ID の鍵がありません。", nameof(keys));
        }

        var parts = new string[keys.Length + 1];
        parts[0] = flow;
        for (var i = 0; i < keys.Length; i++)
        {
            ArgumentNullException.ThrowIfNull(keys[i], nameof(keys));
            var text = Convert.ToString(keys[i], CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new ArgumentException("相関 ID の鍵が空です。", nameof(keys));
            }

            parts[i + 1] = text;
        }

        return string.Join(Separator, parts);
    }
}
