using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Contracts;

/// <summary>
/// ステーションが「空のプレートの枚数」の知らせに付ける番号（docs/domain/system.md「外部とのやり取りと、再起動の決まり」）。
/// ふだんは 1 以上の連番（1ずつ増える）。ステーションが番号を振り直すときは、振り直しの印（通信では -1）を付ける。
/// </summary>
public abstract record EmptyPlatesReportNumber
{
    /// <summary>通信で、振り直しの印を表す値。</summary>
    public const long RestartValue = -1;

    private EmptyPlatesReportNumber()
    {
    }

    /// <summary>振り直しの印。いつでも受け入れ、覚えている番号を忘れる（次は何番でも受け入れる）。</summary>
    public static EmptyPlatesReportNumber Restart { get; } = new RestartMark();

    /// <summary>通信で受け取った値から作る。</summary>
    /// <exception cref="ArgumentOutOfRangeException">1 以上でも -1 でもないとき。</exception>
    public static EmptyPlatesReportNumber From(long value) =>
        value == RestartValue ? Restart
        : value >= 1 ? new Sequence(value)
        : throw new ArgumentOutOfRangeException(nameof(value), value, "空のプレートの知らせの番号は、1 以上か、振り直しの印（-1）にしてください。");

    /// <summary>連番。</summary>
    public sealed record Sequence : EmptyPlatesReportNumber
    {
        internal Sequence(long value) => Value = value;

        /// <summary>番号（1 以上）。</summary>
        public long Value { get; }
    }

    /// <summary>振り直しの印。</summary>
    public sealed record RestartMark : EmptyPlatesReportNumber
    {
        internal RestartMark()
        {
        }
    }
}

/// <summary>「空のプレートの枚数」の知らせを受け入れたか。</summary>
public enum EmptyPlatesReportResult
{
    /// <summary>受け入れて、枚数を置き換えた。</summary>
    Accepted,

    /// <summary>最後に受け入れた番号以下なので、古い（または重なった）知らせとして捨てた。何も変えない。</summary>
    Stale,
}

/// <summary>ステーションから最後に受け入れた「空のプレートの枚数」の知らせの番号（再起動しても残す）。</summary>
public sealed record EmptyPlatesReportNumberConfiguration(StationSerialNumber Station, long Last);
