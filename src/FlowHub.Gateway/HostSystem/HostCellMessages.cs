using System.Text.Json;
using System.Text.Json.Nodes;
using FlowHub.HostLink.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Gateway.HostSystem;

/// <summary>優先度の変更の頼み（読んだもの）。</summary>
internal sealed record HostPriorityChange(WorkId Work, WorkPriority Priority);

/// <summary>
/// セルとしての窓口の、通信の形（JSON）と、上位との連携の公開の形の、読み書き（docs/host-protocol.md「セルとしての窓口」）。
/// 報告の JSON と、搬送の頼みの窓口と同じ形（いるところ、AGV の一覧）は、<see cref="HostMessages"/> が持つ。
/// </summary>
internal static class HostCellMessages
{
    /// <summary>名前（ワークの ID、レシピの名前、サイズ）の長さの上限（DB に残す長さ）。超えたら、読めない頼みとして断る。</summary>
    private const int NameLength = 100;

    /// <summary>入庫の指定を読む。読めなければ null。</summary>
    public static HostDesignationRequest? ParseDesignation(string body) => HostMessages.Parse(body, json =>
        HostMessages.CommandId(json) is { } command
        && Name(json, "workId") is { } work
        && Name(json, "recipe") is { } recipe
        && Name(json, "size") is { } size
        && HostMessages.Optional(json, "priority", HostMessages.Priority, out var priority)
            ? new HostDesignationRequest(command, new WorkId(work), new RecipeId(recipe), new WorkSizeId(size), priority ?? WorkPriority.None)
            : null);

    /// <summary>指定の取り消しを読む（ワークの ID）。読めなければ null。</summary>
    public static WorkId? ParseCancellation(string body) => HostMessages.Parse(body, json => Name(json, "workId") is { } work ? new WorkId(work) : null);

    /// <summary>優先度の変更を読む（優先度を省いたら、順位なしに変える）。読めなければ null。</summary>
    public static HostPriorityChange? ParsePriorityChange(string body) => HostMessages.Parse(body, json =>
        Name(json, "workId") is { } work && HostMessages.Optional(json, "priority", HostMessages.Priority, out var priority)
            ? new HostPriorityChange(new WorkId(work), priority ?? WorkPriority.None)
            : null);

    public static JsonObject Answer(HostDesignationAnswer answer) => answer switch
    {
        HostDesignationAccepted { State: var state } => new JsonObject
        {
            ["result"] = "accepted",
            ["state"] = state switch
            {
                HostDesignationState.Designated => "designated",
                HostDesignationState.AwaitingEntry => "awaitingEntry",
                _ => throw new ArgumentOutOfRangeException(nameof(answer), state, "知らない、受けた指定の様子です。"),
            },
        },
        HostDesignationRefused { Reason: var reason } => new JsonObject { ["result"] = "refused", ["reason"] = RefusalText(reason) },
        _ => throw new ArgumentOutOfRangeException(nameof(answer), answer, "知らない答えです。"),
    };

    public static JsonObject CancelResult(HostDesignationCancelResult result) => new()
    {
        ["result"] = result switch
        {
            HostDesignationCancelResult.Canceled => "canceled",
            HostDesignationCancelResult.NotDesignated => "notDesignated",
            HostDesignationCancelResult.AlreadyMoving => "alreadyMoving",
            HostDesignationCancelResult.DesignatedOnScreen => "designatedOnScreen",
            _ => throw new ArgumentOutOfRangeException(nameof(result), result, "知らない、指定の取り消しの結果です。"),
        },
    };

    public static JsonObject PriorityResult(HostPriorityChangeResult result) => new()
    {
        ["result"] = result switch
        {
            HostPriorityChangeResult.Saved => "saved",
            HostPriorityChangeResult.WorkNotFound => "workNotFound",
            HostPriorityChangeResult.NotDesignated => "notDesignated",
            _ => throw new ArgumentOutOfRangeException(nameof(result), result, "知らない、優先度の変更の結果です。"),
        },
    };

    public static JsonObject StartResult(HostStartResult result) => new()
    {
        ["result"] = result switch
        {
            HostStartResult.Accepted => "accepted",
            HostStartResult.StoppedByPerson => "stoppedOnScreen",
            HostStartResult.MapPublishing => "mapPublishing",
            HostStartResult.MapNeedsRepublish => "mapNeedsRepublish",
            HostStartResult.MapNotPublished => "mapNotPublished",
            _ => throw new ArgumentOutOfRangeException(nameof(result), result, "知らない、スタートの結果です。"),
        },
    };

    /// <summary>運転の停止への答え（停止は、いつでも受ける）。</summary>
    public static JsonObject Stopped() => new() { ["result"] = "accepted" };

    public static JsonObject Works(IEnumerable<HostCellWork> works, IEnumerable<HostCellPendingDesignation> pending) => new()
    {
        ["works"] = new JsonArray([.. works.Select(Work)]),
        ["pendingDesignations"] = new JsonArray([.. pending.Select(p =>
        {
            var json = new JsonObject { ["commandId"] = p.Command.Value, ["workId"] = p.Work.Value, ["recipe"] = p.Recipe.Value, ["size"] = p.Size.Value };
            AddPriority(json, p.Priority);
            return json;
        })]),
    };

    public static JsonObject Devices(IEnumerable<HostCellDevice> devices) => new()
    {
        ["devices"] = new JsonArray([.. devices.Select(d => new JsonObject
        {
            ["serialNumber"] = d.Device.Value,
            ["accepting"] = d.Accepting,
            ["works"] = new JsonArray([.. d.Works.Select(w => (JsonNode)w.Value)]),
        })]),
    };

    /// <summary>全体の状態（運転状態。停止なら、だれが止めたかを添える）。</summary>
    public static JsonObject Status(HostCellStatus status) => status.Hold switch
    {
        HostOperationHold.Running => new JsonObject { ["operation"] = "started" },
        HostOperationHold.StoppedByPerson => new JsonObject { ["operation"] = "stopped", ["stoppedBy"] = "screen" },
        HostOperationHold.StoppedByHost => new JsonObject { ["operation"] = "stopped", ["stoppedBy"] = "host" },
        _ => throw new ArgumentOutOfRangeException(nameof(status), status.Hold, "知らない運転状態です。"),
    };

    /// <summary>指定を断るわけの、通信の言葉（答えと、「指定を断った」の報告で使う）。</summary>
    public static string RefusalText(HostDesignationRefusal reason) => reason switch
    {
        HostDesignationRefusal.Unreadable => "unreadable",
        HostDesignationRefusal.NotLinked => "notLinked",
        HostDesignationRefusal.CommandIdReused => "commandIdReused",
        HostDesignationRefusal.DesignatedOnScreen => "designatedOnScreen",
        HostDesignationRefusal.RecipeNotFound => "recipeNotFound",
        HostDesignationRefusal.SizeNotFound => "sizeNotFound",
        HostDesignationRefusal.AlreadyDesignated => "alreadyDesignated",
        HostDesignationRefusal.InputFormMismatch => "inputFormMismatch",
        HostDesignationRefusal.OutputFormMismatch => "outputFormMismatch",
        HostDesignationRefusal.EntrySourceNotLoader => "entrySourceNotLoader",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、指定を断るわけです。"),
    };

    private static JsonObject Work(HostCellWork work)
    {
        var json = new JsonObject
        {
            ["workId"] = work.Work.Value,
            ["place"] = HostMessages.Place(work.Place),
            ["state"] = work.State switch
            {
                HostCellWorkState.AwaitingDesignation => "awaitingDesignation",
                HostCellWorkState.WaitingForTransport => "waitingForTransport",
                HostCellWorkState.InTransport => "inTransport",
                HostCellWorkState.Processing => "processing",
                HostCellWorkState.ProcessingFinished => "processingFinished",
                HostCellWorkState.NeedsCheck => "needsCheck",
                HostCellWorkState.ReadyToExit => "readyToExit",
                HostCellWorkState.Lost => "lost",
                _ => throw new ArgumentOutOfRangeException(nameof(work), work.State, "知らない、ワークの様子です。"),
            },
        };
        switch (work.Recipe)
        {
            case HostCellDesignated designated:
                json["recipe"] = designated.Recipe.Value;
                json["size"] = designated.Size.Value;
                AddPriority(json, designated.Priority);
                json["completedSteps"] = designated.CompletedSteps;
                json["totalSteps"] = designated.TotalSteps;
                break;
            case HostCellNotDesignated:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(work), work.Recipe, "知らない、指定とレシピの進み具合です。");
        }

        return json;
    }

    /// <summary>優先度を足す（順位なしなら、項目を付けない）。</summary>
    private static void AddPriority(JsonObject json, WorkPriority priority)
    {
        switch (priority)
        {
            case RankedPriority { Order: var rank }:
                json["priority"] = rank;
                break;
            case UnrankedPriority:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(priority), priority, "知らない優先度です。");
        }
    }

    /// <summary>名前（空でない文字。前後の空白を除いて、長さの上限まで）。読めなければ null。</summary>
    private static string? Name(JsonElement json, string name) =>
        HostMessages.String(json, name) is { } value && !string.IsNullOrWhiteSpace(value) && value.Trim().Length <= NameLength ? value : null;
}
