using System.Text.Json;

namespace FlowHub.Gateway;

/// <summary>届いた JSON の項目の読み方（AGV と上位で共通）。</summary>
internal static class JsonFields
{
    /// <summary>文字の項目。ないか、文字でなければ null。</summary>
    public static string? String(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    /// <summary>空でない文字の項目（前後の空白は除かない）。ないか、文字でないか、空白だけなら null。</summary>
    public static string? NonBlank(JsonElement json, string name) =>
        String(json, name) is { } value && !string.IsNullOrWhiteSpace(value) ? value : null;
}
