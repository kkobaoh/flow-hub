using FlowHub.Identity.Contracts;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// 操作の記録（docs/domain/system.md「操作の記録」）に残す、画面の操作の名前。窓口を足したら、ここにも足す（足し忘れは、テストが見つける）。
/// 記録には日本語の名前を残し、読むときに英語の名前を引く。名前は記録にそのまま残るので、あとから変えると、古い記録と新しい記録で名前が違ってしまう。
/// </summary>
internal static class RecordedOperations
{
    /// <summary>記録しない窓口（道の頭）：外の相手からの口（相手ごとの決まりで残す）と、何も変えないもの（死活監視、読んだ印、マップの確かめ）。</summary>
    private static readonly string[] NotRecorded = ["/agv/", "/host/", "/hubs/", "/health/", "/messages/seen", "/map/draft/validate"];

    /// <summary>結果の符号のうち、できたことを表すもの。ほかの符号は、断ったものとみなす。</summary>
    private static readonly HashSet<string> Successes = new(StringComparer.Ordinal)
    {
        "accepted", "allowed", "canceled", "changed", "chosen", "completed", "corrected", "created", "deleted", "designated", "granted",
        "issued", "loaded", "published", "ready", "requested", "reset", "resolved", "resumed", "saved", "started", "stoppingAfterTransfer", "unlocked",
    };

    private static readonly Dictionary<string, LocalizedText> Names = new(StringComparer.Ordinal)
    {
        ["/system/start"] = new("運転をスタートする", "Start the system"),
        ["/system/stop"] = new("運転を停止する", "Stop the system"),

        ["/agvs/{agvSerialNumber}/emergency-stop"] = new("AGV を緊急停止する", "Emergency stop an AGV"),
        ["/agvs/{agvSerialNumber}/alarm-clear"] = new("AGV のアラームを解く", "Clear an AGV alarm"),
        ["/agvs/{agvSerialNumber}/position-reset"] = new("AGV の位置をリセットする", "Reset an AGV position"),
        ["/agvs/{agvSerialNumber}/control"] = new("AGV の操作の状態を変える", "Change an AGV control status"),
        ["/agvs/{agvSerialNumber}/manual/move"] = new("AGV を手で動かす（パネルまで）", "Move an AGV manually (to a panel)"),
        ["/agvs/{agvSerialNumber}/manual/step"] = new("AGV を手で動かす（1つずつ）", "Move an AGV manually (single step)"),
        ["/agvs/{agvSerialNumber}/manual/carrier"] = new("AGV のキャリアを手で動かす", "Move an AGV carrier manually"),
        ["/agv-registrations"] = new("AGV を加える", "Add an AGV"),
        ["/agv-registrations/{id}/edit"] = new("AGV を変える", "Change an AGV"),
        ["/agv-registrations/{id}/align"] = new("AGV の登録をそろえる", "Fix an AGV registration"),
        ["/agv-registrations/{id}/delete"] = new("AGV を消す", "Delete an AGV"),
        ["/agv-types"] = new("AGV の種類を加える", "Add an AGV type"),
        ["/agv-types/{id}/edit"] = new("AGV の種類を変える", "Change an AGV type"),
        ["/agv-types/{id}/delete"] = new("AGV の種類を消す", "Delete an AGV type"),

        ["/transports/{id:long}/cancel"] = new("搬送を取りやめる", "Cancel a transport"),
        ["/transports/{id:long}/cancel-interrupted"] = new("中断した搬送を取りやめる", "Cancel an interrupted transport"),
        ["/transports/{id:long}/retry"] = new("中断した搬送をやり直す", "Retry an interrupted transport"),
        ["/transports/{id:long}/retry-permission"] = new("受け渡しの許可を出し直す", "Request transfer permission again"),
        ["/transports/held/cancel"] = new("待たせている上位の頼みを取りやめる", "Cancel a waiting host request"),

        ["/map/draft"] = new("マップの下書きを保存する", "Save the map draft"),
        ["/map/draft/publish"] = new("マップを公開する", "Publish the map"),
        ["/map/carrier-heights/{panel}"] = new("パネルのキャリアの高さを変える", "Change the carrier height of a panel"),

        ["/consumables"] = new("消耗品の記録を加える", "Add a consumable record"),
        ["/consumables/{id}/edit"] = new("消耗品の記録を変える", "Change a consumable record"),
        ["/consumables/{id}/delete"] = new("消耗品の記録を消す", "Delete a consumable record"),
        ["/consumables/{id}/correct"] = new("要確認の消耗品を直す", "Correct a consumable that needs checking"),
        ["/consumables/{id}/designate"] = new("消耗品の届け先を指名する", "Designate a consumable for delivery"),
        ["/consumables/{id}/cancel-designation"] = new("消耗品の指名を取り消す", "Cancel a consumable designation"),
        ["/consumables/{id}/ship"] = new("消耗品の出庫を頼む", "Request shipment of a consumable"),
        ["/consumables/{id}/cancel-shipment"] = new("消耗品の出庫の頼みを取り消す", "Cancel a shipment request"),
        ["/consumables/replenishments/{variety}/reset"] = new("補充の待ちを取り消す", "Cancel waiting replenishment"),
        ["/consumables/containers/{id}/location"] = new("入れ物の所在を直す", "Correct a container location"),
        ["/consumables/containers/{id}/remove"] = new("入れ物を取り除いたことにする", "Mark a container as removed"),
        ["/devices/{deviceId}/stocker-setting"] = new("ストッカーの設定を変える", "Change stocker settings"),
        ["/devices/{deviceId}/plate-places/{place:int}/resolve-check"] = new("プレートの置き場所を確かめたことにする", "Mark a plate place as checked"),

        ["/works/{id}/designate"] = new("ワークを指定する", "Designate a workpiece"),
        ["/works/{id}/priority"] = new("ワークの優先度を変える", "Change a workpiece priority"),
        ["/works/{id}/rename"] = new("ワークの仮の ID を直す", "Correct a temporary workpiece ID"),
        ["/works/{id}/location"] = new("ワークの所在を直す", "Correct a workpiece location"),
        ["/works/{id}/remove"] = new("ワークを取り除いたことにする", "Mark a workpiece as removed"),
        ["/works/{id}/retry-processing"] = new("加工のリクエストを出し直す", "Resend a processing request"),

        ["/configuration/process-types"] = new("加工の種類を加える", "Add a processing type"),
        ["/configuration/process-types/{id}/delete"] = new("加工の種類を消す", "Delete a processing type"),
        ["/configuration/kinds/{id}/edit"] = new("消耗品の種類の設定を変える", "Change consumable type settings"),
        ["/configuration/plate-types"] = new("プレートの種類を加える", "Add a plate type"),
        ["/configuration/plate-types/{id}/edit"] = new("プレートの種類を変える", "Change a plate type"),
        ["/configuration/plate-types/{id}/delete"] = new("プレートの種類を消す", "Delete a plate type"),
        ["/configuration/plate-carrier"] = new("プレートのキャリアを変える", "Change the plate carrier"),
        ["/configuration/varieties"] = new("品種を加える", "Add a variety"),
        ["/configuration/varieties/{id}/edit"] = new("品種を変える", "Change a variety"),
        ["/configuration/varieties/{id}/delete"] = new("品種を消す", "Delete a variety"),
        ["/configuration/varieties/{id}/expected-arrivals"] = new("入庫する予定の ID を加える", "Add an ID to be received"),
        ["/configuration/expected-arrivals/{consumableId}/delete"] = new("入庫する予定の ID を消す", "Delete an ID to be received"),
        ["/configuration/devices"] = new("装置を加える", "Add a device"),
        ["/configuration/devices/{id}/edit"] = new("装置を変える", "Change a device"),
        ["/configuration/devices/{id}/delete"] = new("装置を消す", "Delete a device"),
        ["/configuration/stations"] = new("ステーションを加える", "Add a station"),
        ["/configuration/stations/{id}/edit"] = new("ステーションを変える", "Change a station"),
        ["/configuration/stations/{id}/delete"] = new("ステーションを消す", "Delete a station"),
        ["/configuration/station-selection"] = new("ステーションの選び方を変える", "Change how stations are chosen"),
        ["/configuration/work-sizes"] = new("ワークのサイズを加える", "Add a workpiece size"),
        ["/configuration/work-sizes/{id}/delete"] = new("ワークのサイズを消す", "Delete a workpiece size"),
        ["/configuration/frame-types"] = new("フレームの種類を加える", "Add a frame type"),
        ["/configuration/frame-types/{id}/delete"] = new("フレームの種類を消す", "Delete a frame type"),
        ["/configuration/device-work-settings"] = new("装置のワークの設定を加える", "Add device workpiece settings"),
        ["/configuration/device-work-settings/{id}/edit"] = new("装置のワークの設定を変える", "Change device workpiece settings"),
        ["/configuration/device-work-settings/{id}/delete"] = new("装置のワークの設定を消す", "Delete device workpiece settings"),
        ["/configuration/work-carriers/{form}"] = new("ワークのキャリアを変える", "Change the workpiece carrier"),
        ["/configuration/work-designation-source"] = new("入庫の指定をするもとを変える", "Change the source of receiving designations"),
        ["/configuration/loaders"] = new("ローダーを加える", "Add a loader"),
        ["/configuration/loaders/{id}/edit"] = new("ローダーを変える", "Change a loader"),
        ["/configuration/loaders/{id}/delete"] = new("ローダーを消す", "Delete a loader"),
        ["/configuration/recipes"] = new("レシピを加える", "Add a recipe"),
        ["/configuration/recipes/{id}/edit"] = new("レシピを変える", "Change a recipe"),
        ["/configuration/recipes/{id}/delete"] = new("レシピを消す", "Delete a recipe"),

        ["/identity/setup/login"] = new("初期設定にログインする", "Log in to setup"),
        ["/identity/setup/administrator"] = new("最初の管理者を作る", "Create the first administrator"),
        ["/identity/user/login"] = new("ログインする", "Log in"),
        ["/identity/user/logout"] = new("ログアウトする", "Log out"),
        ["/identity/user/initial-password"] = new("はじめのパスワードを決める", "Set the first password"),
        ["/identity/user/password"] = new("自分のパスワードを変える", "Change own password"),
        ["/identity/user/language"] = new("自分の画面の言語を変える", "Change own language"),
        ["/identity/user/users"] = new("ユーザーを加える", "Add a user"),
        ["/identity/user/users/role"] = new("ユーザーのロールを変える", "Change a user's role"),
        ["/identity/user/users/temporary-password"] = new("仮のパスワードを出し直す", "Issue a temporary password"),
        ["/identity/user/users/unlock"] = new("ユーザーのロックを外す", "Unlock a user"),
        ["/identity/user/roles/save"] = new("ロールを保存する", "Save a role"),
        ["/identity/user/roles/delete"] = new("ロールを消す", "Delete a role"),
        ["/identity/user/roles/default"] = new("デフォルトのロールを変える", "Change the default role"),
        ["/identity/user/roles/permissions"] = new("ロールのパーミッションを変える", "Change role permissions"),
    };

    private static readonly Dictionary<string, LocalizedText> ByRecordedName = Names.Values.ToDictionary(name => name.Japanese, StringComparer.Ordinal);

    /// <summary>記録する窓口か。</summary>
    /// <param name="pattern">窓口の道の形（<c>/works/{id}/rename</c> など）。</param>
    public static bool IsRecorded(string method, string pattern) =>
        !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !NotRecorded.Any(head => pattern.StartsWith(head, StringComparison.Ordinal));

    /// <summary>操作の名前があるか（テストで、付け忘れを見つける）。</summary>
    public static bool HasName(string pattern) => Names.ContainsKey(pattern.TrimEnd('/'));

    /// <summary>記録に残す操作の名前（日本語）。付け忘れていたら、窓口の道の形をそのまま残す（記録しないよりよい）。</summary>
    public static string NameOf(string pattern) => Names.TryGetValue(pattern.TrimEnd('/'), out var name) ? name.Japanese : pattern;

    /// <summary>記録に残した操作の名前を、画面の言語ごとの名前にする。今はない名前（前の版の記録）は、残したままの文字で出す。</summary>
    public static LocalizedText Translate(string recorded) => ByRecordedName.GetValueOrDefault(recorded, new LocalizedText(recorded, recorded));

    /// <summary>英語の名前に、この文字がある操作の、記録に残した名前（大文字と小文字は区別しない）。</summary>
    public static IReadOnlyList<string> NamedInEnglish(string text) =>
        [.. ByRecordedName.Values.Where(name => name.English.Contains(text, StringComparison.OrdinalIgnoreCase)).Select(name => name.Japanese)];

    /// <summary>できたか。符号がなければ、HTTP の状態コードで決める。</summary>
    public static bool Succeeded(string pattern, int status, string result) =>
        status < StatusCodes.Status400BadRequest
        && (result.Length == 0 || Successes.Contains(result))
        && !(result == "completed" && pattern.StartsWith("/identity/setup/", StringComparison.Ordinal)); // 初期設定では「もう済んでいる」という断り
}
