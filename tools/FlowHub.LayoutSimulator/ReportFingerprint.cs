using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace FlowHub.LayoutSimulator;

/// <summary>
/// 数えた結果の中身を、決まった順の文字にする（同じ結果かを比べるため）。公開のプロパティをすべてたどるので、数字を足しても、ここは直さない。
/// </summary>
internal static class ReportFingerprint
{
    public static string Of(object report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var text = new StringBuilder();
        Write(text, report);
        return text.ToString();
    }

    private static void Write(StringBuilder text, object? value)
    {
        switch (value)
        {
            case null:
                text.Append("null");
                break;
            case string or bool:
                text.Append(value);
                break;
            case IFormattable formattable:
                text.Append(formattable.ToString(null, CultureInfo.InvariantCulture));
                break;
            case IDictionary dictionary:
                // 入れた順は結果の中身ではないので、キーの順に並べる
                var entries = dictionary.Keys.Cast<object>().Select(key => (Key: Of(key), Value: dictionary[key])).OrderBy(e => e.Key, StringComparer.Ordinal);
                WriteAll(text, entries.Select(e => ((string?)e.Key, e.Value)));
                break;
            case IEnumerable items:
                WriteAll(text, items.Cast<object?>().Select(item => ((string?)null, item)));
                break;
            default:
                WriteAll(text, value.GetType().GetProperties(BindingFlags.Instance | BindingFlags.Public)
                    .Where(p => p.GetIndexParameters().Length == 0)
                    .OrderBy(p => p.Name, StringComparer.Ordinal)
                    .Select(p => ((string?)p.Name, p.GetValue(value))));
                break;
        }
    }

    private static void WriteAll(StringBuilder text, IEnumerable<(string? Name, object? Value)> parts)
    {
        text.Append('{');
        foreach (var (name, value) in parts)
        {
            if (name is not null)
            {
                text.Append(name).Append('=');
            }

            Write(text, value);
            text.Append(";\n");
        }

        text.Append('}');
    }
}
