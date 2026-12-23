using System.Globalization;
using FlowHub.Gateway.Agv;
using FlowHub.HostLink.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Api.Composition;

/// <summary>
/// 待つ時間の設定（"00:00:10" の形）。書いていなければ既定の時間。0 以下か読めない値なら、既定の時間で動き、書いた値を覚えておく
/// （起動したときにログと画面で知らせる）。
/// </summary>
/// <param name="Key">設定のキー。</param>
/// <param name="DefaultTimeout">既定の時間。</param>
/// <param name="Effect">何を何秒待つか（{0} に秒数が入る。誤りを知らせる文に使う）。</param>
internal abstract record TimeoutSetting(string Key, TimeSpan DefaultTimeout, string Effect)
{
    /// <summary>外部（装置、ステーション、上位システム）との通信を待つ時間の設定のキー（既定 10秒）。</summary>
    public const string ExternalCallKey = "External:CallTimeout";

    /// <summary>ステーションが出す消耗品の ID を返すのを待つ時間の設定のキー（既定 30秒）。</summary>
    public const string StationPickKey = "Station:PickTimeout";

    /// <summary>ステーションが出す消耗品の ID を返さなかったときに、判断し直すまでの時間の設定のキー（既定 1分）。</summary>
    public const string StationPickRetryKey = "Station:PickRetryAfter";

    /// <summary>受け渡しを始めてから、終わらないと知らせるまでの時間の設定のキー（既定 5分）。</summary>
    public const string TransferOverdueKey = "Dispatching:TransferOverdueAfter";

    /// <summary>補充を頼んでから、入庫されないと知らせるまでの時間の設定のキー（既定 60分）。</summary>
    public const string ReplenishmentOverdueKey = "Consumables:ReplenishmentOverdueAfter";

    /// <summary>出庫を頼んでから、出ないと知らせるまでの時間の設定のキー（既定 60分）。</summary>
    public const string ShipmentOverdueKey = "Consumables:ShipmentOverdueAfter";

    /// <summary>AGV から GET も通知も来なくなってから、通信が切れているおそれにするまでの時間の設定のキー（既定 60秒）。</summary>
    public const string AgvContactLossKey = "Traffic:ContactLossAfter";

    /// <summary>上位へ届かなかった報告を、送り直すまでの間隔の設定のキー（既定 10秒）。</summary>
    public const string HostReportRetryKey = "HostLink:ReportRetryAfter";

    /// <summary>タイマーで待てる一番長い時間（<see cref="CancellationTokenSource"/> が受け付ける上限）。</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    /// <summary>待つ時間。</summary>
    public abstract TimeSpan Timeout { get; }

    /// <summary>外部との通信を待つ時間。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static TimeoutSetting ExternalCall(string? written) => Parse(ExternalCallKey, TimeSpan.FromSeconds(10), "外部との通信は {0} 秒で切ります", written);

    /// <summary>ステーションが出す消耗品の ID を返すのを待つ時間。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static TimeoutSetting StationPick(string? written) => Parse(StationPickKey, TimeSpan.FromSeconds(30), "ステーションが出す消耗品の ID を返すのを {0} 秒待ちます", written);

    /// <summary>ステーションが出す消耗品の ID を返さなかったときに、判断し直すまでの時間。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static TimeoutSetting StationPickRetry(string? written) => Parse(StationPickRetryKey, TimeSpan.FromMinutes(1), "ステーションが出す消耗品の ID を返さなかったら、{0} 秒後に1回だけ判断し直します", written);

    /// <summary>受け渡しを始めてから、終わらないと知らせるまでの時間。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static TimeoutSetting TransferOverdue(string? written) => Parse(TransferOverdueKey, TimeSpan.FromMinutes(5), "受け渡しが {0} 秒を過ぎても終わらなければ知らせます", written);

    /// <summary>補充を頼んでから、入庫されないと知らせるまでの時間。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static TimeoutSetting ReplenishmentOverdue(string? written) => Parse(ReplenishmentOverdueKey, TimeSpan.FromMinutes(60), "補充を頼んでから {0} 秒たっても入庫されなければ知らせます", written);

    /// <summary>出庫を頼んでから、出ないと知らせるまでの時間。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static TimeoutSetting ShipmentOverdue(string? written) => Parse(ShipmentOverdueKey, TimeSpan.FromMinutes(60), "出庫を頼んでから {0} 秒たっても出なければ知らせます", written);

    /// <summary>AGV から GET も通知も来なくなってから、通信が切れているおそれにするまでの時間。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static TimeoutSetting AgvContactLoss(string? written) => Parse(AgvContactLossKey, TimeSpan.FromSeconds(60), "AGV から {0} 秒 GET も通知も来なければ、通信が切れているおそれとして知らせます", written);

    /// <summary>上位へ届かなかった報告を、送り直すまでの間隔。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static TimeoutSetting HostReportRetry(string? written) => Parse(HostReportRetryKey, HostReportSettings.DefaultRetryInterval,"上位へ届かなかった報告は、{0} 秒ごとに送り直します", written);

    /// <summary>送る報告がないあいだ、中身のない確かめを上位へ送る間隔の設定のキー（既定 30秒）。</summary>
    public const string HostCheckKey = "HostLink:CheckInterval";

    /// <summary>送る報告がないあいだ、中身のない確かめを上位へ送る間隔。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static TimeoutSetting HostCheck(string? written) => Parse(HostCheckKey, HostReportSettings.DefaultCheckInterval, "送る報告がないあいだは、{0} 秒ごとに、上位へ中身のない確かめを送ります", written);

    /// <summary>加工が終わる見込みの時刻を過ぎてから、先回りをやめるまでの時間の設定のキー（既定 5分）。</summary>
    public const string HostPrepositionGiveUpKey = "HostLink:PrepositionGiveUpAfter";

    /// <summary>加工が終わる見込みの時刻を過ぎてから、先回りをやめるまでの時間（ワークのコネクテッド）。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static TimeoutSetting HostPrepositionGiveUp(string? written) =>
        Parse(HostPrepositionGiveUpKey, HostPrepositionSettings.DefaultGiveUpAfter, "加工が終わる見込みの時刻を {0} 秒過ぎても、その装置から積む頼みが来なければ、先回りをやめます", written);

    /// <summary>コネクテッドで、頼みを待たせる期限の設定のキー（既定 30分。頼みを受けた時刻から数える）。</summary>
    public const string HostHoldLimitKey = "HostLink:HoldLimit";

    /// <summary>コネクテッドで、頼みを待たせる期限（過ぎたら、装置の知らせを待たずに、スタンダードと同じに運ぶ。docs/domain/host-link.md「待たせる期限」）。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static TimeoutSetting HostHoldLimit(string? written) =>
        Parse(HostHoldLimitKey, HostHoldSettings.DefaultHoldLimit, "装置の知らせを待たせている頼みは、受けてから {0} 秒過ぎたら、知らせを待たずに運びます", written);

    /// <summary>プレートを作れるか、ステーションの応答を待つ時間の設定のキー（既定 5分。頼んだ時刻から数える。2026-12-16）。</summary>
    public const string PlateAnswerKey = "Consumables:PlateAnswerTimeout";

    /// <summary>プレートを作れるか、ステーションの応答を待つ時間。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static TimeoutSetting PlateAnswer(string? written) =>
        Parse(PlateAnswerKey, TimeSpan.FromMinutes(5), "プレートを作れるかのステーションの応答を、頼んでから {0} 秒待ちます", written);

    /// <summary>全台の経路を計画する時間の長さの上限の設定のキー（既定 10分）。</summary>
    public const string PlanningHorizonKey = "Traffic:Planning:Horizon";

    /// <summary>全台の経路を計画する時間の長さの上限（期限ではなく、計算の上限）。</summary>
    public static TimeoutSetting PlanningHorizon(string? written) =>
        Parse(PlanningHorizonKey, new TrafficPlanningOptions().Horizon, "全台の経路は、{0} 秒先まで計画します", written);

    /// <summary>止まらない計画ができたあと、改善にかけてよい時間の上限の設定のキー（既定 0.2秒）。</summary>
    public const string PlanningImprovementBudgetKey = "Traffic:Planning:ImprovementBudget";

    /// <summary>止まらない計画ができたあと、改善にかけてよい時間の上限（期限ではなく、計算の上限）。</summary>
    public static TimeoutSetting PlanningImprovementBudget(string? written) =>
        Parse(PlanningImprovementBudgetKey, new TrafficPlanningOptions().ImprovementBudget, "止まらない計画ができたあと、改善には {0} 秒までかけます", written);

    /// <summary>緊急停止中の AGV を、障害物にして計画を立て直すまでの時間の設定のキー（既定 1分）。</summary>
    public const string EmergencyStopReplanDelayKey = "Traffic:Planning:EmergencyStopReplanDelay";

    /// <summary>緊急停止中の AGV を、障害物にして計画を立て直すまでの時間（止まった時刻から数える）。</summary>
    public static TimeoutSetting EmergencyStopReplanDelay(string? written) =>
        Parse(EmergencyStopReplanDelayKey, new TrafficPlanningOptions().EmergencyStopReplanDelay, "緊急停止が {0} 秒続いたら、その AGV を障害物にして計画を立て直します", written);

    /// <summary>待ちの輪が続いたら、知らせて計画を立て直すまでの時間の設定のキー（既定 10秒）。</summary>
    public const string WaitCycleDelayKey = "Traffic:Planning:WaitCycleDelay";

    /// <summary>待ちの輪が続いたら、知らせて計画を立て直すまでの時間（輪になった時刻から数える）。</summary>
    public static TimeoutSetting WaitCycleDelay(string? written) =>
        Parse(WaitCycleDelayKey, new TrafficPlanningOptions().WaitCycleDelay, "待ちの輪が {0} 秒続いたら、知らせて計画を立て直します", written);

    /// <summary>充電ピンのあるパネルに止まってから、「充電できていない」にするまでの時間の設定のキー（既定 30秒）。</summary>
    public const string ChargeStartGraceKey = "Traffic:Planning:ChargeStartGrace";

    /// <summary>充電ピンのあるパネルに止まってから、充電していなければ「充電できていない」にするまでの時間（止まった時刻から数える）。</summary>
    public static TimeoutSetting ChargeStartGrace(string? written) =>
        Parse(ChargeStartGraceKey, new TrafficPlanningOptions().ChargeStartGrace, "充電ピンのあるパネルに止まって {0} 秒たっても充電していなければ、充電できていないにします", written);

    /// <summary>コマンドを取りに来た GET に、渡すコマンドがないときに待つ時間の設定のキー（既定 25秒）。</summary>
    public const string CommandWaitKey = "Traffic:AgvEndpoints:CommandWait";

    /// <summary>コマンドを取りに来た GET に、渡すコマンドがないときに待つ時間。</summary>
    public static TimeoutSetting CommandWait(string? written) =>
        Parse(CommandWaitKey, new AgvEndpointOptions().CommandWait, "コマンドを取りに来た AGV に、渡すコマンドがなければ {0} 秒待ってから空で答えます", written);

    /// <summary>誤りを知らせる文の、何を何秒待つか。</summary>
    public string EffectText() => string.Format(CultureInfo.InvariantCulture, Effect, Timeout.TotalSeconds);

    private static TimeoutSetting Parse(string key, TimeSpan defaultTimeout, string effect, string? written) =>
        written is null ? new Accepted(key, defaultTimeout, effect, defaultTimeout)
        : TimeSpan.TryParse(written, CultureInfo.InvariantCulture, out var timeout) && timeout > TimeSpan.Zero && timeout <= Longest ? new Accepted(key, defaultTimeout, effect, timeout)
        : new Rejected(key, defaultTimeout, effect, written);

    /// <summary>使える時間が書いてある（または、書いていない）。</summary>
    public sealed record Accepted(string Key, TimeSpan DefaultTimeout, string Effect, TimeSpan Value) : TimeoutSetting(Key, DefaultTimeout, Effect)
    {
        public override TimeSpan Timeout => Value;
    }

    /// <summary>0 以下か読めない値が書いてあるので、既定の時間で動く。</summary>
    /// <param name="Written">設定に書いてあった値。</param>
    public sealed record Rejected(string Key, TimeSpan DefaultTimeout, string Effect, string Written) : TimeoutSetting(Key, DefaultTimeout, Effect)
    {
        public override TimeSpan Timeout => DefaultTimeout;
    }
}
