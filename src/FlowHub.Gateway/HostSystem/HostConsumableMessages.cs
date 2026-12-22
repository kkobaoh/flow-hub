using System.Text.Json;
using System.Text.Json.Nodes;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Gateway.HostSystem;

/// <summary>
/// 消耗品の入れ物の搬送の頼み（消耗品のスタンダード）の JSON の形式（docs/host-protocol.md）への変換と読み取り。共通の読み方と書き方（コマンド ID、優先度、時刻、
/// 置き場所、進み具合）は、ワークの搬送の頼みと同じもの（<see cref="HostMessages"/>）を使う。
/// </summary>
internal static class HostConsumableMessages
{
    /// <summary>入れ物の搬送の頼みを読み取る。形式が読めないときは null。</summary>
    public static HostContainerTransportRequest? ParseTransportRequest(string body) => HostMessages.Parse(body, json =>
        HostMessages.CommandId(json) is { } command && ContainerIdOf(json) is { } container && KindOf(json) is { } kind
        && json.TryGetProperty("destination", out var destinationJson) && Place(destinationJson) is { } destination
        && HostMessages.Optional(json, "source", Place, out var source)
        && HostMessages.Optional(json, "priority", HostMessages.Priority, out var priority)
        && HostMessages.OptionalTime(json, "neededBy", out var neededBy)
            ? new HostContainerTransportRequest(command, container, kind, destination)
            {
                Source = source is null ? HostContainerSource.NotGiven : HostContainerSource.At(source),
                Priority = priority ?? WorkPriority.None,
                NeededBy = neededBy is { } at ? HostNeededBy.At(at) : HostNeededBy.NotGiven,
            }
            : null);

    /// <summary>「物が外へ出た」の知らせを読み取る（外へ出た入れ物の ID）。読めなければ null。</summary>
    public static ContainerId? ParseRemoval(string body) => HostMessages.Parse(body, ContainerIdOf);

    /// <summary>搬送の頼みへの答え（断るわけは、入れ物の言葉で書く）。</summary>
    public static JsonObject Answer(HostRequestAnswer answer) => answer switch
    {
        HostRequestRefused { Reason: var reason } => new JsonObject { ["result"] = "refused", ["reason"] = RefusalText(reason) },
        _ => HostMessages.Answer(answer),
    };

    /// <summary>断るわけ（ワークの言葉の2つは、入れ物の言葉にする。ほかは、ワークの窓口と同じ言葉）。</summary>
    public static string RefusalText(HostRequestRefusal reason) => reason switch
    {
        HostRequestRefusal.UnknownWorkWithoutSource => "unknownContainerWithoutSource",
        HostRequestRefusal.WorkNotTransportable => "containerNotTransportable",
        _ => HostMessages.RefusalText(reason),
    };

    /// <summary>「物が外へ出た」の知らせの結果。</summary>
    public static JsonObject RemovalResult(HostTakenOutResult result) => new()
    {
        ["result"] = result switch
        {
            HostTakenOutResult.Removed => "removed",
            HostTakenOutResult.UnknownWork => "unknownContainer",
            _ => throw new ArgumentOutOfRangeException(nameof(result), result, "知らない結果です。"),
        },
    };

    /// <summary>今ある入れ物の搬送の一覧。</summary>
    public static JsonObject Transports(IEnumerable<HostContainerTransportStatus> transports) => new()
    {
        ["transports"] = new JsonArray([.. transports.Select(t =>
        {
            var json = new JsonObject
            {
                ["commandId"] = t.Command.Value,
                ["containerId"] = t.Container.Value,
                ["kind"] = t.Kind.Value,
                ["source"] = HostMessages.Place(t.Source),
                ["destination"] = HostMessages.Place(t.Destination),
            };
            HostMessages.AddProgress(json, t.Progress, t.Waiting);
            return json;
        })]),
    };

    /// <summary>入れ物の所在の一覧。</summary>
    public static JsonObject Locations(IEnumerable<HostContainerLocation> containers) => new()
    {
        ["containers"] = new JsonArray([.. containers.Select(c => new JsonObject { ["containerId"] = c.Container.Value, ["kind"] = c.Kind.Value, ["place"] = HostMessages.Place(c.Place) })]),
    };

    /// <summary>入れ物の報告（ワークと同じ形で、入れ物の ID を添える）。入れ物の報告でなければ false。</summary>
    public static bool TryWriteReport(JsonObject json, HostReportContent content)
    {
        switch (content)
        {
            case HostContainerProgressReport progress:
                json["type"] = "transportProgress";
                json["commandId"] = progress.Command.Value;
                json["containerId"] = progress.Container.Value;
                HostMessages.AddProgress(json, progress.Progress, progress.Waiting);
                return true;
            case HostContainerLocationReport location:
                json["type"] = "containerLocation";
                json["containerId"] = location.Container.Value;
                json["before"] = HostMessages.Place(location.Before);
                json["after"] = HostMessages.Place(location.After);
                return true;
            case HostContainerIdMismatchReport mismatch:
                json["type"] = "idMismatch";
                json["commandId"] = mismatch.Command.Value;
                json["expectedContainerId"] = mismatch.Expected.Value;
                json["reportedContainerId"] = mismatch.Reported.Value;
                return true;
            default:
                return false;
        }
    }

    private static ContainerId? ContainerIdOf(JsonElement json) =>
        HostMessages.String(json, "containerId") is { } value && !string.IsNullOrWhiteSpace(value) ? new ContainerId(value) : null;

    private static PlateTypeId? KindOf(JsonElement json) =>
        HostMessages.String(json, "kind") is { } value && !string.IsNullOrWhiteSpace(value) ? new PlateTypeId(value.Trim()) : null;

    /// <summary>ステーションか装置（<c>{ "kind": "station", "serialNumber": "ST0001" }</c>）。</summary>
    private static ContainerPlace? Place(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || HostMessages.String(json, "serialNumber") is not { } serialNumber || string.IsNullOrWhiteSpace(serialNumber))
        {
            return null;
        }

        return HostMessages.String(json, "kind") switch
        {
            "station" => ContainerPlace.Station(new StationSerialNumber(serialNumber)),
            "device" => ContainerPlace.Device(new DeviceSerialNumber(serialNumber)),
            _ => null,
        };
    }
}
