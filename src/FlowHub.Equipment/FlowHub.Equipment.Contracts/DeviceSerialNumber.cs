namespace FlowHub.Equipment.Contracts;

/// <summary>
/// 装置のシリアルナンバー。装置を、これだけで見分ける（これまでの「装置の ID」の代わり）。
/// ステーションやローダーのシリアルナンバーと取り違えないように、型を分ける。
/// 決まった形は、大文字のアルファベット2文字と数字4桁（例：DR0001）。形が違うものも受け付ける（空のものだけ断る）。大文字と小文字は区別する
/// （docs/domain/works.md「シリアルナンバー（装置、ステーション、ローダー、AGV）」）。
/// </summary>
public sealed record DeviceSerialNumber
{
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public DeviceSerialNumber(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}
