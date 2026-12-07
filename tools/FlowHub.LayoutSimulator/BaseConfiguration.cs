using System.Text.Json;
using System.Text.Json.Nodes;

namespace FlowHub.LayoutSimulator;

/// <summary>案で使うステーション。</summary>
internal abstract record StationChoice;

/// <summary>もとの構成のステーションを、すべて使う。</summary>
internal sealed record AllStations : StationChoice;

/// <summary>書いたステーションだけを使う。ほかは、置かれていないものとして、もとの構成から外す（受け渡しパネルはマップに残る）。</summary>
internal sealed record OnlyStations(IReadOnlyList<string> Ids) : StationChoice;

/// <summary>
/// もとの構成（初期データと同じ形のファイル）から、この道具が要るところを読む。案に合わせて、使わないステーションを外した構成も作る。
/// </summary>
internal static class BaseConfiguration
{
    private static readonly JsonDocumentOptions Reading = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>もとの構成のステーションのシリアルナンバー（書いてある順）。</summary>
    public static IReadOnlyList<string> StationSerialNumbers(string path) =>
        [.. Stations(Read(path)).Select(SerialNumberOf).OfType<string>()];

    /// <summary>もとの構成のマップで、充電ピンのあるパネル（AGV の動きに渡す）。</summary>
    public static string[] ChargePanels(string path)
    {
        var root = Read(path);
        var map = root["map"] as JsonObject ?? root;
        return map["panels"] is JsonArray panels
            ? [.. panels.OfType<JsonObject>()
                .Where(panel => panel["chargingPin"] is JsonValue pin && pin.GetValueKind() == JsonValueKind.True)
                .Select(IdOf)
                .OfType<string>()]
            : [];
    }

    /// <summary>使うステーションだけを残した、もとの構成の JSON。すべて使うなら、もとのファイルの中身のまま。</summary>
    public static string WithStations(string path, StationChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        switch (choice)
        {
            case AllStations:
                return File.ReadAllText(path);
            case OnlyStations { Ids: var keep }:
                var root = Read(path);
                var stations = Stations(root);
                foreach (var station in stations.Where(s => SerialNumberOf(s) is not { } id || !keep.Contains(id, StringComparer.Ordinal)).ToArray())
                {
                    stations.Remove(station);
                }

                return root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
            default:
                throw new InvalidOperationException($"想定していないステーションの選び方です：{choice}");
        }
    }

    private static JsonObject Read(string path) =>
        JsonNode.Parse(File.ReadAllText(path), documentOptions: Reading) as JsonObject
        ?? throw new ArgumentException($"もとの構成のファイル（{path}）は、JSON のオブジェクトにします。");

    /// <summary>ステーションの並び（なければ、空の並び）。</summary>
    private static JsonArray Stations(JsonObject root) =>
        (root["consumables"] as JsonObject)?["stations"] as JsonArray ?? [];

    private static string? IdOf(JsonNode? node) =>
        node is JsonObject item && item["id"] is JsonValue id && id.TryGetValue<string>(out var value) ? value : null;

    /// <summary>ステーションのシリアルナンバー（初期データの serialNumber）。</summary>
    private static string? SerialNumberOf(JsonNode? node) =>
        node is JsonObject item && item["serialNumber"] is JsonValue id && id.TryGetValue<string>(out var value) ? value : null;
}
