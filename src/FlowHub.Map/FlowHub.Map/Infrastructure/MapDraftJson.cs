using System.Text.Json;
using System.Text.Json.Nodes;
using FlowHub.Map.Contracts;

namespace FlowHub.Map.Infrastructure;

/// <summary>
/// 下書きと、DB に残す JSON（<c>{"format":版,"draft":下書き}</c>）との変換。下書きの形を変えたら版を上げ、前の版を読む道を足す。
/// 版の印のない形（2026-12-21 より前）は、版1として読む。知らない版は、推測で読まずに例外にする（推奨で決定。2026-12-21。覆せます）。
/// </summary>
internal static class MapDraftJson
{
    /// <summary>今の形の版。</summary>
    public const int CurrentFormat = 1;

    private const string FormatProperty = "format";
    private const string DraftProperty = "draft";

    public static string Write(MapDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var root = new JsonObject
        {
            [FormatProperty] = CurrentFormat,
            [DraftProperty] = JsonSerializer.SerializeToNode(draft),
        };
        return root.ToJsonString();
    }

    /// <exception cref="InvalidOperationException">読めない形か、知らない版のとき。</exception>
    public static MapDraft Read(string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var root = JsonNode.Parse(content) as JsonObject ?? throw new InvalidOperationException("保存してある下書きを読めません。");
        if (!root.TryGetPropertyValue(FormatProperty, out var format))
        {
            return Deserialize(root); // 版の印のない形（版1）
        }

        return format?.GetValue<int>() switch
        {
            CurrentFormat => Deserialize(root[DraftProperty]),
            var other => throw new InvalidOperationException($"保存してある下書きの形の版 {other} を知りません（読めるのは {CurrentFormat} まで）。"),
        };
    }

    private static MapDraft Deserialize(JsonNode? node) =>
        node?.Deserialize<MapDraft>() ?? throw new InvalidOperationException("保存してある下書きを読めません。");
}
