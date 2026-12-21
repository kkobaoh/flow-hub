using System.Text.Json;
using FlowHub.Api.Observability;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Tests;

/// <summary>ログの1行（P3。JSON の1オブジェクト）のテスト。</summary>
public sealed class JsonLogLineTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 9, 0, 0, TimeSpan.FromHours(9));

    private static JsonElement Parse(string line)
    {
        Assert.DoesNotContain('\n', line);
        return JsonDocument.Parse(line).RootElement;
    }

    [Fact]
    public void 時刻と重さと分類と番号と文を書く()
    {
        var line = JsonLogLine.Format(new JsonLogEntry(
            Now, LogLevel.Warning, "FlowHub.Traffic", new EventId(12, "Blocked"), "止まった", null, []));

        var json = Parse(line);
        Assert.Equal("2026-12-21T09:00:00.0000000+09:00", json.GetProperty("timestamp").GetString());
        Assert.Equal("Warning", json.GetProperty("level").GetString());
        Assert.Equal("FlowHub.Traffic", json.GetProperty("category").GetString());
        Assert.Equal(12, json.GetProperty("eventId").GetInt32());
        Assert.Equal("Blocked", json.GetProperty("eventName").GetString());
        Assert.Equal("止まった", json.GetProperty("message").GetString());
        Assert.False(json.TryGetProperty("exception", out _));
    }

    [Fact]
    public void 例外は型と中身を書く()
    {
        var line = JsonLogLine.Format(new JsonLogEntry(
            Now, LogLevel.Error, "c", default, "落ちた", new InvalidOperationException("理由\n2行目"), []));

        var exception = Parse(line).GetProperty("exception").GetString();
        Assert.Contains("System.InvalidOperationException", exception, StringComparison.Ordinal);
        Assert.Contains("理由\n2行目", exception, StringComparison.Ordinal);
    }

    [Fact]
    public void 値は型を保って書き相関IDとトレースIDは上にも出す()
    {
        var line = JsonLogLine.Format(new JsonLogEntry(Now, LogLevel.Information, "c", default, "m", null,
        [
            new("AgvId", "AGV-1"),
            new("Count", 3),
            new("Ratio", 0.5),
            new("Done", true),
            new("Nothing", null),
            new("flowhub.correlation_id", "transport:T-1"),
            new("TraceId", "4bf92f3577b34da6a3ce929d0e0e4736"),
        ]));

        var json = Parse(line);
        var properties = json.GetProperty("properties");
        Assert.Equal("AGV-1", properties.GetProperty("AgvId").GetString());
        Assert.Equal(3, properties.GetProperty("Count").GetInt32());
        Assert.Equal(0.5, properties.GetProperty("Ratio").GetDouble());
        Assert.True(properties.GetProperty("Done").GetBoolean());
        Assert.Equal(JsonValueKind.Null, properties.GetProperty("Nothing").ValueKind);
        Assert.Equal("transport:T-1", json.GetProperty("correlationId").GetString());
        Assert.Equal("4bf92f3577b34da6a3ce929d0e0e4736", json.GetProperty("traceId").GetString());
    }

    [Fact]
    public void 同じ名前の値はあとのものを使う()
    {
        var line = JsonLogLine.Format(new JsonLogEntry(Now, LogLevel.Information, "c", default, "m", null,
            [new("Key", "scope"), new("Key", "message")]));

        Assert.Equal("message", Parse(line).GetProperty("properties").GetProperty("Key").GetString());
    }
}
