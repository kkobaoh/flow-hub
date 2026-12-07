namespace FlowHub.Equipment.Contracts;

/// <summary>
/// ステーションのシリアルナンバー。ステーションを、これだけで見分ける（これまでの「ステーションの ID」の代わり）。
/// 装置やローダーのシリアルナンバーと取り違えないように、型を分ける。形の決まりは <see cref="SerialNumber"/>。
/// </summary>
public sealed record StationSerialNumber
{
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public StationSerialNumber(string value)
    {
        Serial = new SerialNumber(value);
    }

    /// <summary>シリアルナンバー（形を読むときに使う）。</summary>
    public SerialNumber Serial { get; }

    public string Value => Serial.Value;

    public override string ToString() => Value;
}
