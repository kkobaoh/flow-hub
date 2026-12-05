using System.Globalization;

namespace FlowHub.Api.Composition;

/// <summary>
/// 外部（装置、ステーション、上位システム）との通信を待つ時間の設定（appsettings の「External:CallTimeout」。"00:00:10" の形）。
/// 書いていなければ既定の 10秒。0 以下か読めない値なら、既定の 10秒で動き、書いた値を覚えておく（起動したときにログと画面で知らせる）。
/// </summary>
internal abstract record ExternalCallTimeoutSetting
{
    /// <summary>設定のキー。</summary>
    public const string Key = "External:CallTimeout";

    /// <summary>既定の時間。</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);

    /// <summary>タイマーで待てる一番長い時間（<see cref="CancellationTokenSource"/> が受け付ける上限）。</summary>
    private static readonly TimeSpan Longest = TimeSpan.FromMilliseconds(uint.MaxValue - 1);

    private ExternalCallTimeoutSetting()
    {
    }

    /// <summary>書いていないときの設定。</summary>
    public static ExternalCallTimeoutSetting Default { get; } = new Accepted(DefaultTimeout);

    /// <summary>通信を待つ時間。</summary>
    public abstract TimeSpan Timeout { get; }

    /// <summary>設定に書いた値を読む。</summary>
    /// <param name="written">設定に書いた値。書いていなければ null。</param>
    public static ExternalCallTimeoutSetting Parse(string? written) =>
        written is null ? Default
        : TimeSpan.TryParse(written, CultureInfo.InvariantCulture, out var timeout) && timeout > TimeSpan.Zero && timeout <= Longest ? new Accepted(timeout)
        : new Rejected(written);

    /// <summary>使える時間が書いてある（または、書いていない）。</summary>
    public sealed record Accepted(TimeSpan Value) : ExternalCallTimeoutSetting
    {
        public override TimeSpan Timeout => Value;
    }

    /// <summary>0 以下か読めない値が書いてあるので、既定の時間で動く。</summary>
    /// <param name="Written">設定に書いてあった値。</param>
    public sealed record Rejected(string Written) : ExternalCallTimeoutSetting
    {
        public override TimeSpan Timeout => DefaultTimeout;
    }
}
