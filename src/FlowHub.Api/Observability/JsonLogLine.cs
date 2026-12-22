using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Observability;

/// <summary>
/// ログの1件。値（<paramref name="Properties"/>）は、スコープ、メッセージの順に並べる（同じ名前はあとのものを使う）。
/// </summary>
internal sealed record JsonLogEntry(
    DateTimeOffset Timestamp,
    LogLevel Level,
    string Category,
    EventId EventId,
    string Message,
    Exception? Exception,
    IReadOnlyList<KeyValuePair<string, object?>> Properties);

/// <summary>
/// ログの1件を、JSON の1行（JSON Lines）にする（P3。2026-12-21）。
/// 相関 ID（<c>flowhub.correlation_id</c>）とトレース ID（<c>TraceId</c>）は、探しやすいように上の段にも出す。
/// </summary>
internal static class JsonLogLine
{
    /// <summary>イベントを届けるトレースが持つ、相関 ID の名前（BuildingBlocks の <c>InProcessEventBus</c> が付ける）。</summary>
    public const string CorrelationIdTag = "flowhub.correlation_id";

    private const string TraceIdKey = "TraceId";

    private static readonly JsonWriterOptions Options = new()
    {
        // 日本語をそのまま書く（ログを人が読むため）。改行や制御文字は逃がす
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Format(JsonLogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var properties = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in entry.Properties)
        {
            properties[key] = value;
        }

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, Options))
        {
            writer.WriteStartObject();
            writer.WriteString("timestamp", entry.Timestamp.ToString("O", CultureInfo.InvariantCulture));
            writer.WriteString("level", entry.Level.ToString());
            writer.WriteString("category", entry.Category);
            if (entry.EventId.Id != 0)
            {
                writer.WriteNumber("eventId", entry.EventId.Id);
            }
            if (entry.EventId.Name is { } eventName)
            {
                writer.WriteString("eventName", eventName);
            }
            writer.WriteString("message", entry.Message);
            if (entry.Exception is { } exception)
            {
                writer.WriteString("exception", exception.ToString());
            }
            if (properties.TryGetValue(CorrelationIdTag, out var correlationId) && correlationId is not null)
            {
                writer.WriteString("correlationId", Text(correlationId));
            }
            if (properties.TryGetValue(TraceIdKey, out var traceId) && traceId is not null)
            {
                writer.WriteString("traceId", Text(traceId));
            }
            if (properties.Count > 0)
            {
                writer.WriteStartObject("properties");
                foreach (var (key, value) in properties)
                {
                    writer.WritePropertyName(key);
                    WriteValue(writer, value);
                }
                writer.WriteEndObject();
            }
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
    }

    private static void WriteValue(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case null:
                writer.WriteNullValue();
                break;
            case bool boolean:
                writer.WriteBooleanValue(boolean);
                break;
            case int or long or short or byte or sbyte or ushort or uint:
                writer.WriteNumberValue(Convert.ToInt64(value, CultureInfo.InvariantCulture));
                break;
            case ulong unsigned:
                writer.WriteNumberValue(unsigned);
                break;
            case double number when double.IsFinite(number):
                writer.WriteNumberValue(number);
                break;
            case float number when float.IsFinite(number):
                writer.WriteNumberValue(number);
                break;
            case decimal number:
                writer.WriteNumberValue(number);
                break;
            default:
                writer.WriteStringValue(Text(value));
                break;
        }
    }

    private static string Text(object value) =>
        Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty;
}
