using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using FlowHub.Equipment.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Traffic.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Gateway.HostSystem;

/// <summary>
/// 上位システムとやり取りする JSON の形式（docs/host-protocol.md）への変換と読み取り。
/// 外から来た値は、ここで値の型に変換して確かめる（確かめを通らないものは、読めない頼み）。
/// </summary>
internal static class HostMessages
{
    private const string Device = "device";
    private const string Loader = "loader";

    /// <summary>搬送の頼みを読み取る。形式が読めない（項目が足りない、値の型が違う、決まりに合わない値）ときは null。</summary>
    public static HostWorkTransportRequest? ParseTransportRequest(string body) => Parse(body, json =>
        CommandId(json) is { } command && WorkIdOf(json, "workId") is { } work
        && Required(json, "destination", Acceptor) is { } destination
        && Optional(json, "source", Acceptor, out var source)
        && Optional(json, "priority", Priority, out var priority)
        && OptionalTime(json, "neededBy", out var neededBy)
            ? new HostWorkTransportRequest(command, work, destination)
            {
                Source = source is null ? HostRequestedSource.NotGiven : HostRequestedSource.At(source),
                Priority = priority ?? WorkPriority.None,
                NeededBy = neededBy is { } at ? HostNeededBy.At(at) : HostNeededBy.NotGiven,
            }
            : null);

    /// <summary>取りやめの頼みを読み取る（取りやめる頼みのコマンド ID）。読めなければ null。</summary>
    public static HostCommandId? ParseCancellation(string body) => Parse(body, CommandId);

    /// <summary>「物が外へ出た」の知らせを読み取る（外へ出たワークの ID）。読めなければ null。</summary>
    public static WorkId? ParseRemoval(string body) => Parse(body, json => WorkIdOf(json, "workId"));

    /// <summary>搬送の頼みへの答え。</summary>
    public static JsonObject Answer(HostRequestAnswer answer) => answer switch
    {
        HostRequestAccepted { Waiting: HostWaitingReason.NotWaiting } => new JsonObject { ["result"] = "accepted" },
        HostRequestAccepted { Waiting: var waiting } => new JsonObject { ["result"] = "accepted", ["waiting"] = WaitingText(waiting) },
        HostRequestRefused { Reason: var reason } => Refused(reason),
        _ => throw new ArgumentOutOfRangeException(nameof(answer), answer, "知らない答えです。"),
    };

    /// <summary>断った（わけを添える）。</summary>
    public static JsonObject Refused(HostRequestRefusal reason) => new() { ["result"] = "refused", ["reason"] = RefusalText(reason) };

    /// <summary>取りやめの頼みの結果（5つを、そのまま答える）。</summary>
    public static JsonObject CancelResult(HostCancelResult result) => new()
    {
        ["result"] = result switch
        {
            HostCancelResult.Canceled => "canceled",
            HostCancelResult.StoppingAfterTransfer => "stoppingAfterTransfer",
            HostCancelResult.CompletingTransport => "completingTransport",
            HostCancelResult.NotCancelable => "notCancelable",
            HostCancelResult.UnknownCommand => "unknownCommand",
            _ => throw new ArgumentOutOfRangeException(nameof(result), result, "知らない取りやめの結果です。"),
        },
    };

    /// <summary>「物が外へ出た」の知らせの結果。</summary>
    public static JsonObject RemovalResult(HostTakenOutResult result) => new()
    {
        ["result"] = result switch
        {
            HostTakenOutResult.Removed => "removed",
            HostTakenOutResult.UnknownWork => "unknownWork",
            _ => throw new ArgumentOutOfRangeException(nameof(result), result, "知らない結果です。"),
        },
    };

    /// <summary>今ある搬送の一覧。</summary>
    public static JsonObject Transports(IEnumerable<HostTransportStatus> transports) => new()
    {
        ["transports"] = new JsonArray([.. transports.Select(t =>
        {
            var json = new JsonObject
            {
                ["commandId"] = t.Command.Value,
                ["workId"] = t.Work.Value,
                ["source"] = Place(t.Source),
                ["destination"] = Place(t.Destination),
            };
            AddProgress(json, t.Progress, t.Waiting);
            return json;
        })]),
    };

    /// <summary>物の所在の一覧。</summary>
    public static JsonObject WorkLocations(IEnumerable<HostWorkLocation> works) => new()
    {
        ["works"] = new JsonArray([.. works.Select(w => new JsonObject { ["workId"] = w.Work.Value, ["place"] = Place(w.Place) })]),
    };

    /// <summary>AGV の一覧（位置と様子）。わからない位置と、まだ届いていない充電残量は、項目を省く。</summary>
    public static JsonObject Agvs(IEnumerable<HostAgvStatus> agvs) => new() { ["agvs"] = new JsonArray([.. agvs.Select(Agv)]) };

    /// <summary>全体の状態。</summary>
    public static JsonObject SystemStatus(HostSystemStatus status) => new() { ["operation"] = OperationText(status.Operation) };

    /// <summary>上位への報告（連番と時刻を付ける）。</summary>
    public static JsonObject Report(HostReport report)
    {
        var json = new JsonObject { ["sequence"] = report.Sequence, ["at"] = TimeText(report.At) };
        switch (report.Content)
        {
            case HostTransportProgressReport progress:
                json["type"] = "transportProgress";
                json["commandId"] = progress.Command.Value;
                AddProgress(json, progress.Progress, progress.Waiting);
                break;
            case HostWorkLocationReport location:
                json["type"] = "workLocation";
                json["workId"] = location.Work.Value;
                json["before"] = Place(location.Before);
                json["after"] = Place(location.After);
                break;
            case HostIdMismatchReport mismatch:
                json["type"] = "idMismatch";
                json["commandId"] = mismatch.Command.Value;
                json["expectedWorkId"] = mismatch.Expected.Value;
                json["reportedWorkId"] = mismatch.Reported.Value;
                break;
            case HostAlarmReport alarm:
                json["type"] = "alarm";
                json["alarm"] = AlarmText(alarm.Alarm);
                json["detail"] = alarm.Detail;
                break;
            case HostOperationReport operation:
                json["type"] = "operation";
                json["state"] = OperationText(operation.State);
                break;

            // ---- セルとしての報告（上位とつなぐインテグレーテッド） ----
            case HostWorkEnteredReport entered:
                json["type"] = "workEntered";
                json["workId"] = entered.Work.Value;
                json["loader"] = entered.Loader.Value;
                json["designation"] = entered.Designation switch
                {
                    HostEntryDesignation.AwaitingDesignation => "awaitingDesignation",
                    HostEntryDesignation.Designated => "designated",
                    _ => throw new ArgumentOutOfRangeException(nameof(report), entered.Designation, "知らない、入庫したワークの指定の様子です。"),
                };
                break;
            case HostWorkDesignatedReport designated:
                json["type"] = "workDesignated";
                json["workId"] = designated.Work.Value;
                json["recipe"] = designated.Recipe.Value;
                json["by"] = designated.By switch
                {
                    HostDesignator.Host => "host",
                    HostDesignator.Screen => "screen",
                    _ => throw new ArgumentOutOfRangeException(nameof(report), designated.By, "知らない、指定した者です。"),
                };
                break;
            case HostDesignationRefusedReport refused:
                json["type"] = "designationRefused";
                json["commandId"] = refused.Command.Value;
                json["workId"] = refused.Work.Value;
                json["reason"] = HostCellMessages.RefusalText(refused.Reason);
                break;
            case HostProcessStepReport step:
                json["type"] = "processStep";
                json["workId"] = step.Work.Value;
                json["step"] = step.Step;
                json["device"] = step.Device.Value;
                json["state"] = step.State switch
                {
                    HostStepState.Started => "started",
                    HostStepState.Finished => "finished",
                    _ => throw new ArgumentOutOfRangeException(nameof(report), step.State, "知らない、工程の様子です。"),
                };
                break;
            case HostWorkReadyToExitReport ready:
                json["type"] = "workReadyToExit";
                json["workId"] = ready.Work.Value;
                json["loader"] = ready.Loader.Value;
                break;
            case HostWorkTakenOutReport takenOut:
                json["type"] = "workTakenOut";
                json["workId"] = takenOut.Work.Value;
                break;
            case HostWorkRenamedReport renamed:
                json["type"] = "workRenamed";
                json["previousWorkId"] = renamed.Previous.Value;
                json["workId"] = renamed.Work.Value;
                break;
            case HostCellTransportReport trip:
                json["type"] = "cellTransport";
                json["transportId"] = trip.Transport;
                json["workId"] = trip.Work.Value;
                json["progress"] = ProgressText(trip.Progress);
                break;

            // ---- 消耗品の入れ物の報告（消耗品のスタンダード。ワークと同じ形で、入れ物の ID を添える） ----
            case var content when HostConsumableMessages.TryWriteReport(json, content):
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(report), report.Content, "知らない報告です。");
        }

        return json;
    }

    /// <summary>中身のない確かめ（連番を付けない）。</summary>
    public static JsonObject Check(DateTimeOffset now) => new() { ["type"] = "check", ["at"] = TimeText(now) };

    internal static T? Parse<T>(string body, Func<JsonElement, T?> read)
        where T : class
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.ValueKind == JsonValueKind.Object ? read(document.RootElement) : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (ArgumentException)
        {
            // 値の型の確かめを通らなかった（長すぎるコマンド ID、形の決まりに合わないシリアルナンバーなど）
            return null;
        }
    }

    internal static HostCommandId? CommandId(JsonElement json) =>
        String(json, "commandId") is { } value && !string.IsNullOrWhiteSpace(value) ? new HostCommandId(value) : null;

    private static WorkId? WorkIdOf(JsonElement json, string name) =>
        String(json, name) is { } value && !string.IsNullOrWhiteSpace(value) ? new WorkId(value) : null;

    /// <summary>なくてはならない項目を読む。ないか、読めなければ null。</summary>
    private static T? Required<T>(JsonElement json, string name, Func<JsonElement, T?> read)
        where T : class =>
        json.TryGetProperty(name, out var value) ? read(value) : null;

    /// <summary>添えなくてよい項目を読む。ないか JSON の null なら、添えていない（<paramref name="value"/> は null で、読めた）。あるのに読めなければ false。</summary>
    internal static bool Optional<T>(JsonElement json, string name, Func<JsonElement, T?> read, out T? value)
        where T : class
    {
        value = null;
        if (!json.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        value = read(element);
        return value is not null;
    }

    /// <summary>添えなくてよい時刻を読む。ないか JSON の null なら、添えていない。あるのに読めなければ false。</summary>
    internal static bool OptionalTime(JsonElement json, string name, out DateTimeOffset? value)
    {
        value = null;
        if (!json.TryGetProperty(name, out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        value = Time(element);
        return value is not null;
    }

    /// <summary>装置かローダー（<c>{ "kind": "device", "serialNumber": "FR0001" }</c>）。</summary>
    private static WorkAcceptor? Acceptor(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object || String(json, "serialNumber") is not { } serialNumber || string.IsNullOrWhiteSpace(serialNumber))
        {
            return null;
        }

        return String(json, "kind") switch
        {
            Device => WorkAcceptor.Device(new DeviceSerialNumber(serialNumber)),
            Loader => WorkAcceptor.Loader(new LoaderSerialNumber(serialNumber)),
            _ => null,
        };
    }

    /// <summary>優先度（1 以上の整数）。</summary>
    internal static WorkPriority? Priority(JsonElement json) =>
        json.ValueKind == JsonValueKind.Number && json.TryGetInt32(out var rank) && rank >= 1 ? WorkPriority.Rank(rank) : null;

    /// <summary>時刻（ISO 8601。時差か Z を付ける。付いていない時刻は、どこの時刻かわからないので読まない）。</summary>
    private static DateTimeOffset? Time(JsonElement json) =>
        json.ValueKind == JsonValueKind.String && json.GetString() is { } text && HasOffset(text)
        && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var time)
            ? time
            : null;

    /// <summary>時刻の文字の終わりに、時差（+09:00 の形）か Z が付いているか。</summary>
    private static bool HasOffset(string text) =>
        text.EndsWith('Z') || (text.Length >= 6 && text[^6] is '+' or '-' && text[^3] == ':');

    internal static string? String(JsonElement json, string name) =>
        json.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string TimeText(DateTimeOffset time) => time.ToString("O", CultureInfo.InvariantCulture);

    internal static void AddProgress(JsonObject json, HostTransportProgress progress, HostWaitingReason waiting)
    {
        json["progress"] = ProgressText(progress);
        if (waiting != HostWaitingReason.NotWaiting)
        {
            json["waiting"] = WaitingText(waiting);
        }
    }

    internal static JsonObject Place(HostWorkPlace place)
    {
        var json = new JsonObject
        {
            ["kind"] = place.Kind switch
            {
                HostWorkPlaceKind.Loader => Loader,
                HostWorkPlaceKind.Device => Device,
                HostWorkPlaceKind.Station => "station",
                HostWorkPlaceKind.Agv => "agv",
                HostWorkPlaceKind.Unknown => "unknown",
                HostWorkPlaceKind.Outside => "outside",
                _ => throw new ArgumentOutOfRangeException(nameof(place), place.Kind, "知らない、いるところの種類です。"),
            },
        };
        if (place.Kind is HostWorkPlaceKind.Loader or HostWorkPlaceKind.Device or HostWorkPlaceKind.Station)
        {
            json["serialNumber"] = place.SerialNumber;
        }

        return json;
    }

    private static JsonObject Agv(HostAgvStatus agv)
    {
        var json = new JsonObject { ["serialNumber"] = agv.Agv.Value };
        switch (agv.Position)
        {
            case KnownAgvPosition known:
                json["panel"] = known.Panel.Value;
                json["heading"] = known.Heading.Degrees;
                break;
            case UnknownAgvPosition:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(agv), agv.Position, "知らない位置です。");
        }

        json["state"] = agv.State switch
        {
            AgvState.Unregistered => "unregistered",
            AgvState.ResettingPosition => "resettingPosition",
            AgvState.Idle => "idle",
            AgvState.Moving => "moving",
            AgvState.EmergencyStopped => "emergencyStopped",
            AgvState.Error => "error",
            _ => throw new ArgumentOutOfRangeException(nameof(agv), agv.State, "知らない AGV の状態です。"),
        };
        json["control"] = agv.Control switch
        {
            ControlStatus.Auto => "auto",
            ControlStatus.AssignmentPaused => "assignmentPaused",
            ControlStatus.Manual => "manual",
            ControlStatus.Locked => "locked",
            ControlStatus.Detached => "detached",
            _ => throw new ArgumentOutOfRangeException(nameof(agv), agv.Control, "知らないコントロールステータスです。"),
        };
        switch (agv.Battery)
        {
            case BatteryReported reported:
                json["batteryPercent"] = reported.Percent;
                break;
            case BatteryNotReported:
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(agv), agv.Battery, "知らない充電残量です。");
        }

        json["charging"] = agv.Charging switch
        {
            AgvChargingStatus.Unknown => "unknown",
            AgvChargingStatus.Charging => "charging",
            AgvChargingStatus.NotCharging => "notCharging",
            AgvChargingStatus.Failed => "failed",
            _ => throw new ArgumentOutOfRangeException(nameof(agv), agv.Charging, "知らない充電の様子です。"),
        };
        json["contactMaybeLost"] = agv.ContactMaybeLost;
        return json;
    }

    internal static string RefusalText(HostRequestRefusal reason) => reason switch
    {
        HostRequestRefusal.Unreadable => "unreadable",
        HostRequestRefusal.NotLinked => "notLinked",
        HostRequestRefusal.CommandIdReused => "commandIdReused",
        HostRequestRefusal.UnknownWorkWithoutSource => "unknownWorkWithoutSource",
        HostRequestRefusal.SourceMismatch => "sourceMismatch",
        HostRequestRefusal.WorkNotTransportable => "workNotTransportable",
        HostRequestRefusal.AlreadyInTransport => "alreadyInTransport",
        HostRequestRefusal.DestinationNotRegistered => "destinationNotRegistered",
        HostRequestRefusal.DestinationCannotAccept => "destinationCannotAccept",
        HostRequestRefusal.TooManyOrMixed => "tooManyOrMixed",
        HostRequestRefusal.SourceNotRegistered => "sourceNotRegistered",
        HostRequestRefusal.CarrierNotDecided => "carrierNotDecided",
        HostRequestRefusal.UnknownKind => "unknownKind",
        HostRequestRefusal.KindMismatch => "kindMismatch",
        _ => throw new ArgumentOutOfRangeException(nameof(reason), reason, "知らない、断るわけです。"),
    };

    internal static string WaitingText(HostWaitingReason waiting) => waiting switch
    {
        HostWaitingReason.OperationStopped => "operationStopped",
        HostWaitingReason.NoAgvForCarrier => "noAgvForCarrier",
        HostWaitingReason.NoAgvForSpecialTransfer => "noAgvForSpecialTransfer",
        HostWaitingReason.NoRoute => "noRoute",
        HostWaitingReason.DestinationNotAccepting => "destinationNotAccepting",
        HostWaitingReason.SourceNotFinished => "sourceNotFinished",
        _ => throw new ArgumentOutOfRangeException(nameof(waiting), waiting, "知らない、待っているわけです。"),
    };

    internal static string ProgressText(HostTransportProgress progress) => progress switch
    {
        HostTransportProgress.Accepted => "accepted",
        HostTransportProgress.AgvAssigned => "agvAssigned",
        HostTransportProgress.Loaded => "loaded",
        HostTransportProgress.Unloaded => "unloaded",
        HostTransportProgress.Completed => "completed",
        HostTransportProgress.Interrupted => "interrupted",
        HostTransportProgress.Canceled => "canceled",
        HostTransportProgress.Waiting => "waiting",
        _ => throw new ArgumentOutOfRangeException(nameof(progress), progress, "知らない進み具合です。"),
    };

    private static string AlarmText(HostAlarm alarm) => alarm switch
    {
        HostAlarm.TransferOverdue => "transferOverdue",
        HostAlarm.TransferNotGranted => "transferNotGranted",
        HostAlarm.TransferGrantFailed => "transferGrantFailed",
        HostAlarm.AgvError => "agvError",
        HostAlarm.AgvEmergencyStopped => "agvEmergencyStopped",
        HostAlarm.AgvContactLost => "agvContactLost",
        HostAlarm.HoldLimitPassed => "holdLimitPassed",
        HostAlarm.WorkNeedsCheck => "workNeedsCheck",
        HostAlarm.WorkLost => "workLost",
        _ => throw new ArgumentOutOfRangeException(nameof(alarm), alarm, "知らない警報です。"),
    };

    private static string OperationText(HostOperationState state) => state switch
    {
        HostOperationState.Started => "started",
        HostOperationState.Stopped => "stopped",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "知らない運転状態です。"),
    };
}
