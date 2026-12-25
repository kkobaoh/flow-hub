using FlowHub.Consumables.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.Identity.Contracts;
using FlowHub.Notifications.Contracts;
using FlowHub.Traffic.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>
/// 起動は止めないが、人に知らせることを、ログ（Warning）と画面で知らせる（基本の原則5）：設定の誤り、再起動で所在がわからなくなったもの、
/// ワークの搬送のモードが変わったこと、AGV の登録の食い違い。
/// </summary>
internal sealed partial class StartupWarnings(INoticeBoard notices, ILogger logger)
{
    /// <summary>設定の誤り（使えない時間、使わないキー）を知らせる。上位とつながない現場では、上位との連携の設定は読まないので、誤りも知らせない。</summary>
    public async Task SettingsAsync(FlowHubSettings settings, HostLinkProfile profile, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        foreach (var setting in settings.TimeoutSettingsUsedIn(profile))
        {
            await RejectedSettingAsync(setting, cancellationToken).ConfigureAwait(false);
        }

        await UnusedKeysAsync(settings.UnusedKeys, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>交通整理にだけ登録されている AGV があり、動かさないことを知らせる。</summary>
    public Task AgvOnlyInTrafficAsync(AgvSerialNumber agv, CancellationToken cancellationToken) => AgvMismatchAsync(agv, missing: "配車", registeredIn: new("走行", "traffic control"), cancellationToken);

    /// <summary>配車にだけ登録されている AGV があり、動かさないことを知らせる。</summary>
    public Task AgvOnlyInDispatchingAsync(AgvSerialNumber agv, CancellationToken cancellationToken) => AgvMismatchAsync(agv, missing: "交通整理", registeredIn: new("配車", "dispatching"), cancellationToken);

    /// <param name="missing">登録されていない側（ログの言葉で「交通整理」か「配車」）。</param>
    /// <param name="registeredIn">登録されている側（画面の言葉で「走行」か「配車」）。</param>
    private async Task AgvMismatchAsync(AgvSerialNumber agv, string missing, LocalizedText registeredIn, CancellationToken cancellationToken)
    {
        LogMissingIn(agv.ToString(), missing);
        await notices.PostAsync(
            new("AGV の登録が食い違っています", "AGV registration is inconsistent"),
            new($"{agv} は{registeredIn.Japanese}の側にだけ登録されているので、動かしていません。AGV と AGV の種類の登録の画面で、登録をそろえてください。", $"{agv} is registered only in {registeredIn.English}, so it is not being moved. Make the registrations match on the AGV registration screen."),
            NoticeAudience.WithPermission(PermissionName.ViewAgvs), cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Agv} は {Missing} に登録されていないので、登録しませんでした。交通整理と配車の両方に登録してください。")]
    private partial void LogMissingIn(string agv, string missing);

    /// <summary>再起動したときに、記録で AGV の中にあったので所在不明にした入れ物（消耗品のスタンダード）を、ログと画面で知らせる（基本の原則5）。</summary>
    public async Task ContainersLostOnRestartAsync(IReadOnlyList<ContainerRecord> lost, CancellationToken cancellationToken)
    {
        if (lost.Count == 0)
        {
            return;
        }

        var ids = NoticeText.List(lost.Select(c => c.Id));
        LogContainersLostOnRestart(ids.Japanese);
        await notices.PostAsync(
            new("再起動したので、AGV の中にあった入れ物を所在不明にしました", "Containers on AGVs were marked as location unknown after a restart"),
            new($"{ids.Japanese} は、再起動する前は AGV の中にありましたが、積んだ搬送が残らないので、どこにあるかわかりません。現物を確かめて、消耗品の検索と手入力の画面の入れ物の一覧で、所在を直してください。", $"{ids.English} were on an AGV before the restart. Transports with a load on board are not kept across a restart, so their location is unknown. Check the actual containers, then correct their locations in the container list on the consumable search and manual entry screen."),
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "再起動したので、AGV の中にあった入れ物 {Ids} を所在不明にしました（積んだ搬送が残らないため）。")]
    private partial void LogContainersLostOnRestart(string ids);

    /// <summary>再起動したときに、記録で AGV の中にあったので所在不明にした消耗品を、ログと画面で知らせる（基本の原則5）。</summary>
    public async Task LostOnRestartAsync(IReadOnlyList<ConsumableId> lost, CancellationToken cancellationToken)
    {
        if (lost.Count == 0)
        {
            return;
        }

        var ids = NoticeText.List(lost);
        LogLostOnRestart(ids.Japanese);
        await notices.PostAsync(
            new("再起動したので、AGV の中にあった消耗品を所在不明にしました", "Consumables on AGVs were marked as location unknown after a restart"),
            new($"{ids.Japanese} は、再起動する前は AGV の中にありましたが、積んだ搬送が残らないので、どこにあるかわかりません。現物を確かめて、消耗品の検索と手入力で直してください。", $"{ids.English} were on an AGV before the restart. Transports with a load on board are not kept across a restart, so their location is unknown. Check the actual items, then correct them on the consumable search and manual entry screen."),
            NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "再起動したので、AGV の中にあった消耗品 {Ids} を所在不明にしました（積んだ搬送が残らないため）。")]
    private partial void LogLostOnRestart(string ids);

    /// <summary>
    /// 再起動したときに、AGV が積んでいたので頼みを終えたプレートを、ログと画面で知らせる（docs/domain/system.md「外部とのやり取りと、再起動の決まり」。D9。基本の原則5）。
    /// </summary>
    public async Task PlatesLostOnRestartAsync(IReadOnlyList<PlateRequestRecord> lost, CancellationToken cancellationToken)
    {
        foreach (var plate in lost)
        {
            var where = $"{plate.Device} の置き場所{plate.Place}";
            LogPlateLostOnRestart(plate.Id.ToString(), where);
            await notices.PostAsync(
                new("再起動したので、AGV が積んでいたプレートを所在不明にしました", "A plate on an AGV was marked as location unknown after a restart"),
                new($"{where} へ届ける途中だったプレート {plate.Id} は、再起動する前は AGV の中にありましたが、積んだ搬送が残らないので、どこにあるかわかりません。頼みを終えました。現物を確かめてください。", $"Plate {plate.Id}, on its way to place {plate.Place} of {plate.Device}, was on an AGV before the restart. Transports with a load on board are not kept across a restart, so its location is unknown. The request for it was closed. Check the actual plate."),
                NoticeAudience.WithPermission(PermissionName.ViewConsumables), cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "再起動したので、AGV が積んでいたプレート {Plate}（{Where} へ届ける途中）を所在不明にし、頼みを終えました（積んだ搬送が残らないため）。")]
    private partial void LogPlateLostOnRestart(string plate, string where);

    /// <summary>待つ時間の設定が誤っていたら、既定の時間で動くことを、ログと画面で知らせる。</summary>
    private async Task RejectedSettingAsync(TimeoutSetting setting, CancellationToken cancellationToken)
    {
        if (setting is not TimeoutSetting.Rejected { Written: var written })
        {
            return;
        }

        var effect = setting.EffectText();
        LogRejectedTimeout(setting.Key, written, effect);
        await notices.PostAsync(
            new("設定の誤り", "Invalid setting"),
            new($"{setting.Key} の「{written}」は使えないので、{effect}。0 より長い時間を \"00:00:10\" の形で書いてください。", $"\"{written}\" cannot be used for {setting.Key}, so the default of {setting.DefaultTimeout.TotalSeconds:0.###} s is used. Write a time longer than 0 in the form \"00:00:10\"."),
            NoticeAudience.Administrators, cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Key} の「{Written}」は使えないので、既定の時間で動きます（{Effect}）。0 より長い時間を \"00:00:10\" の形で書いてください。")]
    private partial void LogRejectedTimeout(string key, string written, string effect);

    /// <summary>書いてあっても読まないキーを、ログと画面（管理者へ）で知らせる（起動は止めない。docs/domain/system.md「設定の誤りの基準」）。</summary>
    private async Task UnusedKeysAsync(IReadOnlyList<string> keys, CancellationToken cancellationToken)
    {
        foreach (var key in keys)
        {
            LogUnusedKey(key);
            await notices.PostAsync(
                new("設定の誤り", "Invalid setting"),
                new($"{key} は使わないキーなので、読みません。AGV との通信が切れたとみなす時間は {TimeoutSetting.AgvContactLossKey} に書いてください（今は {TimeoutSetting.AgvContactLossKey} の値で動いています）。", $"{key} is not used, so it is not read. Write the time after which an AGV is considered offline in {TimeoutSetting.AgvContactLossKey} (the value of {TimeoutSetting.AgvContactLossKey} is in effect now)."),
                NoticeAudience.Administrators, cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "{Key} は使わないキーなので、読みません（AGV との通信が切れたとみなす時間は Traffic:ContactLossAfter に書く）。")]
    private partial void LogUnusedKey(string key);

    /// <summary>モードを変えて再起動して、前のモードの知らせの覚えを捨てたときの、画面のメッセージの題。</summary>
    internal static readonly LocalizedText WorkModeChangedTitle = new("ワークの搬送のモードが変わったので、前のモードの知らせの覚えを捨てました", "Workpiece transport mode changed, so remembered reports from the previous mode were discarded");

    /// <summary>前の起動のモードがわからないまま、残っていた知らせの覚えを捨てたときの、画面のメッセージの題。</summary>
    internal static readonly LocalizedText WorkModeUnrecordedTitle = new("前の起動のワークの搬送のモードがわからないので、残っていた知らせの覚えを捨てました", "The previous workpiece transport mode is unknown, so the remembered reports were discarded");

    /// <summary>
    /// モードを変えて再起動して前のモードの知らせの覚えを捨てたら、ログと画面で1回知らせる（docs/domain/host-link.md「モードを変えたとき」。基本の原則5）。
    /// 前の起動のモードがわからない（初めての起動か、印を残す前の DB）ときは、捨てたものがあるときだけ知らせる。
    /// </summary>
    public async Task WorkModeChangedAsync(WorkModeChange change, WorkModeMark current, CancellationToken cancellationToken)
    {
        var currentLabel = LabelOf(current);
        LocalizedText kept = new(
            "ワークの記録（所在、レシピ、終わった工程の数など）は残しています。装置とローダーの知らせは「まだ受けていない」から始めます。",
            "Workpiece records (locations, recipes, finished steps and so on) are kept. Device and loader reports start again from \"not received yet\".");
        switch (change)
        {
            case WorkModeChange.Same:
                return;
            case WorkModeChange.Changed(var previous, var signals, var designations):
                var previousLabel = LabelOf(previous);
                LogWorkModeChanged(previousLabel.Japanese, currentLabel.Japanese, signals, designations);
                await notices.PostAsync(
                    WorkModeChangedTitle,
                    new($"前の起動は{previousLabel.Japanese}、今の起動は{currentLabel.Japanese}です。前のモードで覚えていた、装置とローダーの知らせの覚え（{signals} 件）と、まだ当てていない入庫の前の指定（{designations} 件）を捨てました。{kept.Japanese}", $"The previous run was {previousLabel.English}; this run is {currentLabel.English}. The device and loader reports remembered in the previous mode ({signals}) and the advance receiving designations not yet used ({designations}) were discarded. {kept.English}"),
                    NoticeAudience.WithPermission(PermissionName.ViewWorks), cancellationToken).ConfigureAwait(false);
                return;
            case WorkModeChange.Unrecorded(var signals, var designations):
                if (signals == 0 && designations == 0)
                {
                    return;
                }

                LogWorkModeUnrecorded(currentLabel.Japanese, signals, designations);
                await notices.PostAsync(
                    WorkModeUnrecordedTitle,
                    new($"今の起動は{currentLabel.Japanese}です。どのモードで覚えたかわからない、装置とローダーの知らせの覚え（{signals} 件）と、まだ当てていない入庫の前の指定（{designations} 件）を捨てました。{kept.Japanese}", $"This run is {currentLabel.English}. The device and loader reports remembered in an unknown mode ({signals}) and the advance receiving designations not yet used ({designations}) were discarded. {kept.English}"),
                    NoticeAudience.WithPermission(PermissionName.ViewWorks), cancellationToken).ConfigureAwait(false);
                return;
            default:
                throw new InvalidOperationException($"知らない、モードを比べた結果です（{change}）。");
        }
    }

    /// <summary>画面とログに出す、ワークの搬送のモードの名前。</summary>
    private static LocalizedText LabelOf(WorkModeMark mark) => (mark.Work, mark.IntegratedLinked) switch
    {
        (HostLinkMode.Standard, _) => new("スタンダード", "Standard"),
        (HostLinkMode.Connected, _) => new("コネクテッド", "Connected"),
        (HostLinkMode.Integrated, false) => new("インテグレーテッド（上位とつながない）", "Integrated (not connected to a host system)"),
        (HostLinkMode.Integrated, true) => new("インテグレーテッド（上位とつなぐ）", "Integrated (connected to a host system)"),
        _ => throw new InvalidOperationException($"知らないモードです（{mark.Work}）。"),
    };

    [LoggerMessage(Level = LogLevel.Warning, Message = "ワークの搬送のモードが {Previous} から {Current} に変わったので、前のモードの知らせの覚え {Signals} 件と、まだ当てていない入庫の前の指定 {Designations} 件を捨てました。")]
    private partial void LogWorkModeChanged(string previous, string current, int signals, int designations);

    [LoggerMessage(Level = LogLevel.Warning, Message = "前の起動のワークの搬送のモードがわからないので（今は {Current}）、残っていた知らせの覚え {Signals} 件と、まだ当てていない入庫の前の指定 {Designations} 件を捨てました。")]
    private partial void LogWorkModeUnrecorded(string current, int signals, int designations);

    /// <summary>起動のときに、上位とつながないのに入庫の指定をするもとが「上位」になっていることを知らせる、画面のメッセージの文。</summary>
    internal static readonly LocalizedText DesignationSourceWithoutHost =
        new("入庫の指定をするもとが「上位システム」になっていますが、上位システムとつなぐ設定（HostLink:WorkHost）になっていません。だれも入庫の指定をできなくなるので、画面で指定できるようにして動いています。上位システムとつなぐか、消耗品の構成の「レシピ」タブで、入庫の指定をするもとを「画面」に直してください。", "The source of receiving designations is set to the host system, but the connection to a host system (HostLink:WorkHost) is not configured. Nobody could make designations, so designations from the screen are allowed for now. Either connect a host system, or set the source to the screen on the Recipes tab of the consumable configuration screen.");

    /// <summary>
    /// 上位とつながないインテグレーテッド（スタンドアロン）なのに、入庫の指定をするもとが「上位」なら、設定の誤りとして、ログと画面で知らせる
    /// （起動は止めない。画面で指定できるようにして動かす。docs/domain/host-link.md「画面からの指定と、入庫の指定をするもと」）。
    /// </summary>
    public async Task DesignationSourceWithoutHostAsync(
        HostLinkProfile profile, HostScreenDesignation screenDesignation, CancellationToken cancellationToken)
    {
        if (!profile.WorkStandalone || screenDesignation != HostScreenDesignation.StandingIn)
        {
            return;
        }

        LogDesignationSourceWithoutHost();
        await notices.PostAsync(new("設定の誤り", "Invalid setting"), DesignationSourceWithoutHost, NoticeAudience.Administrators, cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "入庫の指定をするもとが「上位システム」ですが、上位システムとつなぐ設定（HostLink:WorkHost）になっていません。だれも指定できなくなるので、画面で指定できるようにして動きます。")]
    private partial void LogDesignationSourceWithoutHost();
}
