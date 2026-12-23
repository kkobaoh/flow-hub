using FlowHub.Api.Database;
using FlowHub.HostLink.Contracts;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;
using FlowHub.Simulator;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Gateway.Agv;
using Microsoft.Extensions.Configuration;

namespace FlowHub.Api.Composition;

/// <summary>
/// 起動に使う設定。appsettings の「Database」「Traffic:Planning:…」（ContactLossAfter は読まない）「Traffic:AgvEndpoints:CommandWait」「Consumables:PlateAnswerTimeout」「Simulator」「InitialData:Path」「System:StartOnLaunch」「Notifications:Capacity」「Map:MinimumCrossDistanceMm」「Consumables:HistoryRetentionDays」「Identity:OperationRetentionDays」「External:CallTimeout」「Station:PickTimeout」「Station:PickRetryAfter」「Dispatching:TransferOverdueAfter」「Consumables:ReplenishmentOverdueAfter」「Traffic:ContactLossAfter」「HostLink:WorkMode」「HostLink:ConsumableMode」「HostLink:ReportCapacity」「HostLink:ReportRetryAfter」「HostLink:CheckInterval」「HostLink:HostUrl」「HostLink:ApiKey」「HostLink:PreviousApiKey」から読む。
/// 書いていないものは既定値。
/// </summary>
/// <param name="InitialDataPath">開発用の初期データのファイル。指定しなければ、初期データは入れない。</param>
/// <param name="StartOnLaunch">起動したらすぐ、運転状態をスタートにするか（開発用。指定しなければ停止から始める）。</param>
/// <param name="NoticeCapacity">画面で知らせるメッセージを、新しいほうから何件残すか。</param>
/// <param name="MinimumCrossDistanceMm">マップの検証で、隣り合うパネルの十字の交点の間に求める最小の距離（mm）。</param>
/// <param name="HistoryRetentionDays">消耗品のこれまでの動きを残す日数（1以上）。これより古い記録は消す。</param>
internal sealed record FlowHubSettings(
    DatabaseOptions Database,
    TrafficPlanningOptions Planning,
    AgvEndpointOptions AgvEndpoints,
    SimulatorOptions Simulator,
    string? InitialDataPath = null,
    bool StartOnLaunch = false,
    int NoticeCapacity = InMemoryNotices.DefaultCapacity,
    int MinimumCrossDistanceMm = MapValidationOptions.DefaultMinimumCrossDistanceMm,
    bool HasSetupPassword = false,
    TimeSpan? AdministratorIdleTimeout = null,
    int HistoryRetentionDays = FlowHubSettings.DefaultHistoryRetentionDays)
{
    /// <summary>外部（装置、ステーション、上位システム）との通信を待つ時間。</summary>
    public TimeoutSetting ExternalCallTimeout { get; init; } = TimeoutSetting.ExternalCall(null);

    /// <summary>ステーションが出す消耗品の ID を返すのを待つ時間。</summary>
    public TimeoutSetting StationPickTimeout { get; init; } = TimeoutSetting.StationPick(null);

    /// <summary>ステーションが出す消耗品の ID を返さなかったときに、判断し直すまでの時間。</summary>
    public TimeoutSetting StationPickRetry { get; init; } = TimeoutSetting.StationPickRetry(null);

    /// <summary>受け渡しを始めてから、終わらないと知らせるまでの時間。</summary>
    public TimeoutSetting TransferOverdue { get; init; } = TimeoutSetting.TransferOverdue(null);

    /// <summary>出庫を頼んでから、出ないと知らせるまでの時間。</summary>
    public TimeoutSetting ShipmentOverdue { get; init; } = TimeoutSetting.ShipmentOverdue(null);

    /// <summary>補充を頼んでから、入庫されないと知らせるまでの時間。</summary>
    public TimeoutSetting ReplenishmentOverdue { get; init; } = TimeoutSetting.ReplenishmentOverdue(null);

    /// <summary>AGV から GET も通知も来なくなってから、通信が切れているおそれにするまでの時間。</summary>
    public TimeoutSetting AgvContactLoss { get; init; } = TimeoutSetting.AgvContactLoss(null);

    /// <summary>プレートを作れるか、ステーションの応答を待つ時間。</summary>
    public TimeoutSetting PlateAnswerTimeout { get; init; } = TimeoutSetting.PlateAnswer(null);

    /// <summary>
    /// 全台の計画（<see cref="Planning"/>）と、コマンドを取りに来た GET を待つ時間（<see cref="AgvEndpoints"/>）を読んだ設定
    /// （誤りを、起動のときに知らせるため。<see cref="Read"/> で読んだときだけ入る）。
    /// </summary>
    public IReadOnlyList<TimeoutSetting> TrafficTimeoutSettings { get; init; } = [];

    /// <summary>待つ時間の設定すべて（誤りを、起動のときに知らせるため）。</summary>
    public IReadOnlyList<TimeoutSetting> TimeoutSettings =>
    [
        ExternalCallTimeout, StationPickTimeout, StationPickRetry, TransferOverdue, ReplenishmentOverdue, ShipmentOverdue, AgvContactLoss, PlateAnswerTimeout,
        HostReportRetry, HostCheck, HostPrepositionGiveUp, HostHoldLimit, .. TrafficTimeoutSettings,
    ];

    /// <summary>
    /// 待つ時間の設定のうち、その連携のしかたで使うもの（使わない設定の誤りは、知らせない）：上位への報告の設定は報告を送るときだけ、
    /// 先回りと待たせる期限の設定は、ワークの搬送がコネクテッドのときだけ使う。
    /// </summary>
    public IEnumerable<TimeoutSetting> TimeoutSettingsUsedIn(HostLinkProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return TimeoutSettings.Where(setting =>
            setting == HostReportRetry || setting == HostCheck ? profile.SendsReports
            : setting == HostPrepositionGiveUp || setting == HostHoldLimit ? profile.WorkConnected
            : true);
    }

    /// <summary>
    /// 書いてあっても読まないキー（起動のときに、使わないキーとして管理者へ知らせる）。今は、AGV との通信が切れたとみなす時間の古いキー
    /// <see cref="UnusedContactLossKey"/>（<see cref="TimeoutSetting.AgvContactLossKey"/> の1つにまとめた。2026-12-16）。
    /// </summary>
    public IReadOnlyList<string> UnusedKeys { get; init; } = [];

    /// <summary>AGV との通信が切れたとみなす時間の、使わなくなったキー（<see cref="TimeoutSetting.AgvContactLossKey"/> だけを読む）。</summary>
    public const string UnusedContactLossKey = "Traffic:Planning:ContactLossAfter";

    /// <summary>ワークの搬送の、上位システムとの連携のモード（書いていなければ、インテグレーテッド）。</summary>
    public HostLinkModeSetting WorkHostLink { get; init; } = HostLinkModeSetting.Work(null);

    /// <summary>消耗品の搬送の、上位システムとの連携のモード（書いていなければ、インテグレーテッド）。</summary>
    public HostLinkModeSetting ConsumableHostLink { get; init; } = HostLinkModeSetting.Consumable(null);

    /// <summary>ワークのインテグレーテッドで、上位とつなぐか（書いていなければ、つながない＝スタンドアロン）。</summary>
    public WorkHostSetting WorkHost { get; init; } = WorkHostSetting.Read(null);

    /// <summary>上位へ届く前の報告を、ためておく上限の設定のキー（件数。既定 10,000 件）。</summary>
    public const string HostReportCapacityKey = "HostLink:ReportCapacity";

    /// <summary>上位へ届く前の報告を、ためておく上限（件数）。</summary>
    public int HostReportCapacity { get; init; } = HostReportSettings.DefaultCapacity;

    /// <summary>上位へ届かなかった報告を、送り直すまでの間隔。</summary>
    public TimeoutSetting HostReportRetry { get; init; } = TimeoutSetting.HostReportRetry(null);

    /// <summary>送る報告がないあいだ、中身のない確かめを上位へ送る間隔。</summary>
    public TimeoutSetting HostCheck { get; init; } = TimeoutSetting.HostCheck(null);

    /// <summary>上位システムとの通信の設定（報告を送る先の上位の URL、上位からの窓口を守るキー、仮の上位を使うか）。</summary>
    public HostConnectionSetting HostConnection { get; init; } = HostConnectionSetting.None;

    /// <summary>報告の帳面の決めごと（上限、送り直す間隔、確かめの間隔。上位の返事を待つ時間は、外部との通信を待つ時間と同じ）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">上限が 1 件より少ないとき（設定の誤り）。</exception>
    public HostReportSettings HostReports =>
        HostReportCapacity >= 1
            ? new HostReportSettings(HostReportCapacity, HostReportRetry.Timeout, ExternalCallTimeout.Timeout, HostCheck.Timeout)
            : throw new ArgumentOutOfRangeException(nameof(HostReportCapacity), HostReportCapacity, $"{HostReportCapacityKey} は 1 以上にしてください。");

    /// <summary>加工が終わる見込みの時刻を過ぎてから、先回りをやめるまでの時間（ワークのコネクテッド）。</summary>
    public TimeoutSetting HostPrepositionGiveUp { get; init; } = TimeoutSetting.HostPrepositionGiveUp(null);

    /// <summary>装置から取りに来るまで待った時間の記録を残す日数の設定のキー（既定 365 日）。</summary>
    public const string HostPickupWaitRetentionDaysKey = "HostLink:PickupWaitRetentionDays";

    /// <summary>装置から取りに来るまで待った時間の記録を残す日数（1以上）。これより古い記録は消す。</summary>
    public int HostPickupWaitRetentionDays { get; init; } = HostPrepositionSettings.DefaultPickupWaitRetentionDays;

    /// <summary>先回りの決めごと（やめるまでの時間、待った時間の記録を残す長さ。見直す間隔は既定）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">残す日数が1より小さいとき（設定の誤り）。</exception>
    public HostPrepositionSettings HostPreposition =>
        HostPickupWaitRetentionDays >= 1
            ? new HostPrepositionSettings(HostPrepositionGiveUp.Timeout, HostPrepositionSettings.DefaultRetryInterval, TimeSpan.FromDays(HostPickupWaitRetentionDays))
            : throw new ArgumentOutOfRangeException(nameof(HostPickupWaitRetentionDays), HostPickupWaitRetentionDays, $"{HostPickupWaitRetentionDaysKey} は1以上にしてください。");

    /// <summary>コネクテッドで、頼みを待たせる期限（頼みを受けた時刻から数える。過ぎたら、スタンダードと同じに運ぶ）。</summary>
    public TimeoutSetting HostHoldLimit { get; init; } = TimeoutSetting.HostHoldLimit(null);

    /// <summary>頼みを待たせる決めごと（待たせる期限）。</summary>
    public HostHoldSettings HostHold => new(HostHoldLimit.Timeout);

    /// <summary>消耗品のこれまでの動きを残す日数の既定値（1年）。</summary>
    public const int DefaultHistoryRetentionDays = 365;

    /// <param name="contentRoot">アプリのフォルダー。初期データのファイルの場所は、ここからの場所として読む。</param>
    public static FlowHubSettings Read(IConfiguration configuration, string contentRoot)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var initialData = configuration["InitialData:Path"];

        // 全台の計画とコマンドを待つ時間も、ほかの待つ時間と同じく、0 以下か読めなければ既定で動いて知らせる（2026-12-16）
        var horizon = TimeoutSetting.PlanningHorizon(configuration[TimeoutSetting.PlanningHorizonKey]);
        var budget = TimeoutSetting.PlanningImprovementBudget(configuration[TimeoutSetting.PlanningImprovementBudgetKey]);
        var stopDelay = TimeoutSetting.EmergencyStopReplanDelay(configuration[TimeoutSetting.EmergencyStopReplanDelayKey]);
        var waitCycle = TimeoutSetting.WaitCycleDelay(configuration[TimeoutSetting.WaitCycleDelayKey]);
        var chargeGrace = TimeoutSetting.ChargeStartGrace(configuration[TimeoutSetting.ChargeStartGraceKey]);
        var commandWait = TimeoutSetting.CommandWait(configuration[TimeoutSetting.CommandWaitKey]);

        // 通信が切れたとみなす時間は Traffic:ContactLossAfter の1つだけを読む（全台の計画の側のキーは、書いてあれば、使わないキーとして知らせる）
        var planning = new TrafficPlanningOptions
        {
            Horizon = horizon.Timeout,
            ImprovementBudget = budget.Timeout,
            EmergencyStopReplanDelay = stopDelay.Timeout,
            WaitCycleDelay = waitCycle.Timeout,
            ChargeStartGrace = chargeGrace.Timeout,
        };
        return new FlowHubSettings(
            configuration.GetSection("Database").Get<DatabaseOptions>() ?? new DatabaseOptions(),
            planning,
            new AgvEndpointOptions { CommandWait = commandWait.Timeout },
            configuration.GetSection("Simulator").Get<SimulatorOptions>() ?? new SimulatorOptions(),
            string.IsNullOrWhiteSpace(initialData) ? null : Path.Combine(contentRoot, initialData),
            configuration.GetValue<bool>("System:StartOnLaunch"),
            configuration.GetValue("Notifications:Capacity", InMemoryNotices.DefaultCapacity),
            configuration.GetValue("Map:MinimumCrossDistanceMm", MapValidationOptions.DefaultMinimumCrossDistanceMm),
            !string.IsNullOrEmpty(configuration[IdentitySettings.SetupPasswordKey]),
            configuration.GetValue<TimeSpan?>(IdentitySettings.AdministratorIdleTimeoutKey),
            configuration.GetValue("Consumables:HistoryRetentionDays", DefaultHistoryRetentionDays))
        {
            ExternalCallTimeout = TimeoutSetting.ExternalCall(configuration[TimeoutSetting.ExternalCallKey]),
            StationPickTimeout = TimeoutSetting.StationPick(configuration[TimeoutSetting.StationPickKey]),
            StationPickRetry = TimeoutSetting.StationPickRetry(configuration[TimeoutSetting.StationPickRetryKey]),
            TransferOverdue = TimeoutSetting.TransferOverdue(configuration[TimeoutSetting.TransferOverdueKey]),
            ShipmentOverdue = TimeoutSetting.ShipmentOverdue(configuration[TimeoutSetting.ShipmentOverdueKey]),
            ReplenishmentOverdue = TimeoutSetting.ReplenishmentOverdue(configuration[TimeoutSetting.ReplenishmentOverdueKey]),
            AgvContactLoss = TimeoutSetting.AgvContactLoss(configuration[TimeoutSetting.AgvContactLossKey]),
            PlateAnswerTimeout = TimeoutSetting.PlateAnswer(configuration[TimeoutSetting.PlateAnswerKey]),
            TrafficTimeoutSettings = [horizon, budget, stopDelay, waitCycle, chargeGrace, commandWait],
            UnusedKeys = configuration[UnusedContactLossKey] is null ? [] : [UnusedContactLossKey],
            WorkHostLink = HostLinkModeSetting.Work(configuration[HostLinkModeSetting.WorkKey]),
            ConsumableHostLink = HostLinkModeSetting.Consumable(configuration[HostLinkModeSetting.ConsumableKey]),
            WorkHost = WorkHostSetting.Read(configuration[WorkHostSetting.Key]),
            HostReportCapacity = configuration.GetValue(HostReportCapacityKey, HostReportSettings.DefaultCapacity),
            HostReportRetry = TimeoutSetting.HostReportRetry(configuration[TimeoutSetting.HostReportRetryKey]),
            HostCheck = TimeoutSetting.HostCheck(configuration[TimeoutSetting.HostCheckKey]),
            HostPrepositionGiveUp = TimeoutSetting.HostPrepositionGiveUp(configuration[TimeoutSetting.HostPrepositionGiveUpKey]),
            HostHoldLimit = TimeoutSetting.HostHoldLimit(configuration[TimeoutSetting.HostHoldLimitKey]),
            HostPickupWaitRetentionDays = configuration.GetValue(HostPickupWaitRetentionDaysKey, HostPrepositionSettings.DefaultPickupWaitRetentionDays),
            OperationRetentionDays = configuration.GetValue(OperationRetentionDaysKey, DefaultHistoryRetentionDays),
            HostConnection = HostConnectionSetting.Read(configuration[HostConnectionSetting.HostUrlKey], configuration[HostConnectionSetting.ApiKeyKey], configuration[HostConnectionSetting.PreviousApiKeyKey]),
        };
    }

    /// <summary>マップを公開するときの検証のオプション。</summary>
    public MapValidationOptions MapValidation => new() { MinimumCrossDistanceMm = MinimumCrossDistanceMm };

    /// <summary>消耗品のこれまでの動きを残す期間。</summary>
    /// <exception cref="ArgumentOutOfRangeException">残す日数が1より小さいとき（設定の誤り）。</exception>
    /// <summary>画面の操作の記録を残す日数の設定のキー。</summary>
    public const string OperationRetentionDaysKey = "Identity:OperationRetentionDays";

    /// <summary>画面の操作の記録を残す日数（1以上）。これより古い記録は消す。</summary>
    public int OperationRetentionDays { get; init; } = DefaultHistoryRetentionDays;

    /// <summary>画面の操作の記録を残す期間。</summary>
    /// <exception cref="ArgumentOutOfRangeException">日数が1より小さいとき（設定の誤り）。</exception>
    public TimeSpan OperationRetention =>
        OperationRetentionDays >= 1
            ? TimeSpan.FromDays(OperationRetentionDays)
            : throw new ArgumentOutOfRangeException(nameof(OperationRetentionDays), OperationRetentionDays, OperationRetentionDaysKey + " は1以上にしてください。");

    public TimeSpan HistoryRetention =>
        HistoryRetentionDays >= 1
            ? TimeSpan.FromDays(HistoryRetentionDays)
            : throw new ArgumentOutOfRangeException(nameof(HistoryRetentionDays), HistoryRetentionDays, "Consumables:HistoryRetentionDays は1以上にしてください。");
}
