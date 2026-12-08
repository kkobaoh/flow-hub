namespace FlowHub.Equipment.Contracts;

/// <summary>
/// ローダーのシリアルナンバー。ローダーを、これだけで見分ける。
/// 装置やステーションのシリアルナンバーと取り違えないように、型を分ける。形の決まりは <see cref="SerialNumber"/>。
/// </summary>
public sealed record LoaderSerialNumber
{
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public LoaderSerialNumber(string value)
    {
        Serial = new SerialNumber(value);
    }

    /// <summary>シリアルナンバー（形を読むときに使う）。</summary>
    public SerialNumber Serial { get; }

    public string Value => Serial.Value;

    public override string ToString() => Value;
}
