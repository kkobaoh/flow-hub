namespace FlowHub.Equipment.Contracts;

/// <summary>
/// 装置のシリアルナンバー。装置を、これだけで見分ける（これまでの「装置の ID」の代わり）。
/// ステーションやローダーのシリアルナンバーと取り違えないように、型を分ける。形の決まりは <see cref="SerialNumber"/>。
/// </summary>
public sealed record DeviceSerialNumber
{
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public DeviceSerialNumber(string value)
    {
        Serial = new SerialNumber(value);
    }

    /// <summary>シリアルナンバー（形を読むときに使う）。</summary>
    public SerialNumber Serial { get; }

    public string Value => Serial.Value;

    public override string ToString() => Value;
}
