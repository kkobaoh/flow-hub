namespace FlowHub.Equipment.Contracts;

/// <summary>
/// ローダーのシリアルナンバー。ローダーを、これだけで見分ける。
/// 装置やステーションのシリアルナンバーと取り違えないように、型を分ける。
/// 決まった形は、大文字のアルファベット2文字と数字4桁（例：DR0001）。形が違うものも受け付ける（空のものだけ断る）。大文字と小文字は区別する
/// （docs/domain/works.md「シリアルナンバー（装置、ステーション、ローダー、AGV）」）。
/// </summary>
public sealed record LoaderSerialNumber
{
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public LoaderSerialNumber(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}
