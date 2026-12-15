namespace FlowHub.Equipment.Contracts;

/// <summary>
/// シリアルナンバー。装置、ステーション、ローダーを、これだけで見分ける（docs/domain/works.md「シリアルナンバー（装置、ステーション、ローダー、AGV）」）。
/// </summary>
/// <remarks>
/// 決まった形は、大文字のアルファベット2文字と数字4桁（例：DR0001）。形が違うものも受け付ける（空のものだけ断る）。
/// 大文字と小文字は区別する。
/// </remarks>
public sealed record SerialNumber
{
    private const int PrefixLength = 2;
    private const int DigitCount = 4;

    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public SerialNumber(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    /// <summary>決まった形か、違う形か。決まった形なら、先頭の2文字と通し番号を読める。</summary>
    public SerialForm Form
    {
        get
        {
            var prefix = Value.AsSpan(0, Math.Min(PrefixLength, Value.Length));
            var digits = Value.AsSpan(prefix.Length);
            if (Value.Length != PrefixLength + DigitCount || prefix.ContainsAnyExceptInRange('A', 'Z') || digits.ContainsAnyExceptInRange('0', '9'))
            {
                return new NonStandardSerialForm();
            }

            var number = 0;
            foreach (var digit in digits)
            {
                number = (number * 10) + (digit - '0');
            }

            return new StandardSerialForm(prefix.ToString(), number);
        }
    }

    public override string ToString() => Value;
}

/// <summary>シリアルナンバーの形。</summary>
public abstract record SerialForm
{
    private protected SerialForm()
    {
    }
}

/// <summary>決まった形（大文字のアルファベット2文字と数字4桁）。</summary>
public sealed record StandardSerialForm : SerialForm
{
    internal StandardSerialForm(string Prefix, int Number)
    {
        this.Prefix = Prefix;
        this.Number = Number;
    }

    /// <summary>先頭の2文字。どんな加工ができるか（装置の種類の既定の値）を表す。</summary>
    public string Prefix { get; }

    /// <summary>通し番号（0〜9999）。</summary>
    public int Number { get; }
}

/// <summary>決まった形と違う形。受け付けるが、先頭の2文字と通し番号は読めない。</summary>
public sealed record NonStandardSerialForm : SerialForm
{
    internal NonStandardSerialForm()
    {
    }
}
