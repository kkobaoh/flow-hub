using FlowHub.Identity.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// 操作の記録（docs/domain/system.md「操作の記録」）に残す、画面の操作の名前。窓口を足したら、ここにも足す（足し忘れは、テストが見つける）。
/// 名前は記録にそのまま残るので、あとから変えると、古い記録と新しい記録で名前が違ってしまう。
/// </summary>
internal static class RecordedOperations
{
    /// <summary>記録しない窓口（道の頭）：外の相手からの口（相手ごとの決まりで残す）と、何も変えないもの（死活監視、読んだ印、マップの確かめ）。</summary>
    private static readonly string[] NotRecorded = ["/agv/", "/host/", "/hubs/", "/health/", "/messages/seen", "/map/draft/validate"];

    /// <summary>結果の符号のうち、できたことを表すもの。ほかの符号は、断ったものとみなす。</summary>
    private static readonly HashSet<string> Successes = new(StringComparer.Ordinal)
    {
        "accepted", "allowed", "canceled", "changed", "completed", "corrected", "created", "deleted", "designated", "granted",
        "issued", "loaded", "published", "ready", "requested", "reset", "resolved", "resumed", "saved", "started", "stoppingAfterTransfer", "unlocked",
    };

    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["/system/start"] = "運転をスタートする",
        ["/system/stop"] = "運転を停止する",

        ["/agvs/{agvSerialNumber}/emergency-stop"] = "AGV を緊急停止する",
        ["/agvs/{agvSerialNumber}/alarm-clear"] = "AGV のアラームを解く",
        ["/agvs/{agvSerialNumber}/position-reset"] = "AGV の位置をリセットする",
        ["/agvs/{agvSerialNumber}/control"] = "AGV の操作の状態を変える",
        ["/agvs/{agvSerialNumber}/manual/move"] = "AGV を手で動かす（パネルまで）",
        ["/agvs/{agvSerialNumber}/manual/step"] = "AGV を手で動かす（1つずつ）",
        ["/agvs/{agvSerialNumber}/manual/carrier"] = "AGV のキャリアを手で動かす",
        ["/agv-registrations"] = "AGV を加える",
        ["/agv-registrations/{id}/edit"] = "AGV を変える",
        ["/agv-registrations/{id}/align"] = "AGV の登録をそろえる",
        ["/agv-registrations/{id}/delete"] = "AGV を消す",
        ["/agv-types"] = "AGV の種類を加える",
        ["/agv-types/{id}/edit"] = "AGV の種類を変える",
        ["/agv-types/{id}/delete"] = "AGV の種類を消す",

        ["/transports/{id:long}/cancel"] = "搬送を取りやめる",
        ["/transports/{id:long}/cancel-interrupted"] = "中断した搬送を取りやめる",
        ["/transports/{id:long}/retry"] = "中断した搬送をやり直す",
        ["/transports/{id:long}/retry-permission"] = "受け渡しの許可を出し直す",
        ["/transports/held/cancel"] = "待たせている上位の頼みを取りやめる",

        ["/map/draft"] = "マップの下書きを保存する",
        ["/map/draft/publish"] = "マップを公開する",
        ["/map/carrier-heights/{panel}"] = "パネルのキャリアの高さを変える",

        ["/consumables"] = "消耗品の記録を加える",
        ["/consumables/{id}/edit"] = "消耗品の記録を変える",
        ["/consumables/{id}/delete"] = "消耗品の記録を消す",
        ["/consumables/{id}/correct"] = "要確認の消耗品を直す",
        ["/consumables/{id}/designate"] = "消耗品の届け先を指名する",
        ["/consumables/{id}/cancel-designation"] = "消耗品の指名を取り消す",
        ["/consumables/{id}/ship"] = "消耗品の出庫を頼む",
        ["/consumables/{id}/cancel-shipment"] = "消耗品の出庫の頼みを取り消す",
        ["/consumables/replenishments/{variety}/reset"] = "補充の待ちを取り消す",
        ["/consumables/containers/{id}/location"] = "入れ物の所在を直す",
        ["/consumables/containers/{id}/remove"] = "入れ物を取り除いたことにする",
        ["/devices/{deviceId}/stocker-setting"] = "ストッカーの設定を変える",
        ["/devices/{deviceId}/plate-places/{place:int}/resolve-check"] = "プレートの置き場所を確かめたことにする",

        ["/works/{id}/designate"] = "ワークを指定する",
        ["/works/{id}/priority"] = "ワークの優先度を変える",
        ["/works/{id}/rename"] = "ワークの仮の ID を直す",
        ["/works/{id}/location"] = "ワークの所在を直す",
        ["/works/{id}/remove"] = "ワークを取り除いたことにする",
        ["/works/{id}/retry-processing"] = "加工のリクエストを出し直す",

        ["/configuration/process-types"] = "加工の種類を加える",
        ["/configuration/process-types/{id}/delete"] = "加工の種類を消す",
        ["/configuration/kinds/{id}/edit"] = "消耗品の種類の設定を変える",
        ["/configuration/plate-types"] = "プレートの種類を加える",
        ["/configuration/plate-types/{id}/edit"] = "プレートの種類を変える",
        ["/configuration/plate-types/{id}/delete"] = "プレートの種類を消す",
        ["/configuration/plate-carrier"] = "プレートのキャリアを変える",
        ["/configuration/varieties"] = "品種を加える",
        ["/configuration/varieties/{id}/edit"] = "品種を変える",
        ["/configuration/varieties/{id}/delete"] = "品種を消す",
        ["/configuration/varieties/{id}/expected-arrivals"] = "入庫する予定の ID を加える",
        ["/configuration/expected-arrivals/{consumableId}/delete"] = "入庫する予定の ID を消す",
        ["/configuration/devices"] = "装置を加える",
        ["/configuration/devices/{id}/edit"] = "装置を変える",
        ["/configuration/devices/{id}/delete"] = "装置を消す",
        ["/configuration/stations"] = "ステーションを加える",
        ["/configuration/stations/{id}/edit"] = "ステーションを変える",
        ["/configuration/stations/{id}/delete"] = "ステーションを消す",
        ["/configuration/station-selection"] = "ステーションの選び方を変える",
        ["/configuration/work-sizes"] = "ワークのサイズを加える",
        ["/configuration/work-sizes/{id}/delete"] = "ワークのサイズを消す",
        ["/configuration/frame-types"] = "フレームの種類を加える",
        ["/configuration/frame-types/{id}/delete"] = "フレームの種類を消す",
        ["/configuration/device-work-settings"] = "装置のワークの設定を加える",
        ["/configuration/device-work-settings/{id}/edit"] = "装置のワークの設定を変える",
        ["/configuration/device-work-settings/{id}/delete"] = "装置のワークの設定を消す",
        ["/configuration/work-carriers/{form}"] = "ワークのキャリアを変える",
        ["/configuration/work-designation-source"] = "入庫の指定をするもとを変える",
        ["/configuration/loaders"] = "ローダーを加える",
        ["/configuration/loaders/{id}/edit"] = "ローダーを変える",
        ["/configuration/loaders/{id}/delete"] = "ローダーを消す",
        ["/configuration/recipes"] = "レシピを加える",
        ["/configuration/recipes/{id}/edit"] = "レシピを変える",
        ["/configuration/recipes/{id}/delete"] = "レシピを消す",

        ["/identity/setup/login"] = "初期設定にログインする",
        ["/identity/setup/administrator"] = "最初の管理者を作る",
        ["/identity/user/login"] = "ログインする",
        ["/identity/user/logout"] = "ログアウトする",
        ["/identity/user/initial-password"] = "はじめのパスワードを決める",
        ["/identity/user/password"] = "自分のパスワードを変える",
        ["/identity/user/language"] = "自分の画面の言語を変える",
        ["/identity/user/users"] = "ユーザーを加える",
        ["/identity/user/users/role"] = "ユーザーのロールを変える",
        ["/identity/user/users/temporary-password"] = "仮のパスワードを出し直す",
        ["/identity/user/users/unlock"] = "ユーザーのロックを外す",
        ["/identity/user/roles/save"] = "ロールを保存する",
        ["/identity/user/roles/delete"] = "ロールを消す",
        ["/identity/user/roles/default"] = "デフォルトのロールを変える",
        ["/identity/user/roles/permissions"] = "ロールのパーミッションを変える",
    };

    /// <summary>記録する窓口か。</summary>
    /// <param name="pattern">窓口の道の形（<c>/works/{id}/rename</c> など）。</param>
    public static bool IsRecorded(string method, string pattern) =>
        !HttpMethods.IsGet(method) && !HttpMethods.IsHead(method) && !NotRecorded.Any(head => pattern.StartsWith(head, StringComparison.Ordinal));

    /// <summary>操作の名前があるか（テストで、付け忘れを見つける）。</summary>
    public static bool HasName(string pattern) => Names.ContainsKey(pattern.TrimEnd('/'));

    /// <summary>操作の名前。付け忘れていたら、窓口の道の形をそのまま残す（記録しないよりよい）。</summary>
    public static string NameOf(string pattern) => Names.GetValueOrDefault(pattern.TrimEnd('/'), pattern);

    /// <summary>できたか。符号がなければ、HTTP の状態コードで決める。</summary>
    public static bool Succeeded(string pattern, int status, string result) =>
        status < StatusCodes.Status400BadRequest
        && (result.Length == 0 || Successes.Contains(result))
        && !(result == "completed" && pattern.StartsWith("/identity/setup/", StringComparison.Ordinal)); // 初期設定では「もう済んでいる」という断り
}
