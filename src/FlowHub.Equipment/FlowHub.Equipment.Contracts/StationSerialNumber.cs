namespace FlowHub.Equipment.Contracts;

/// <summary>
/// ステーションのシリアルナンバー。ステーションを、これだけで見分ける（これまでの「ステーションの ID」の代わり）。
/// 装置やローダーのシリアルナンバーと取り違えないように、型を分ける。
/// 決まった形は、大文字のアルファベット2文字と数字4桁（例：DR0001）。形が違うものも受け付ける（空のものだけ断る）。大文字と小文字は区別する
/// （docs/domain/works.md「シリアルナンバー（装置、ステーション、ローダー、AGV）」）。
/// </summary>
public sealed record StationSerialNumber
{
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public StationSerialNumber(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}
