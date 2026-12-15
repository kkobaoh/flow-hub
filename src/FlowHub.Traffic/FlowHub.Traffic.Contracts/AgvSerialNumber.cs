namespace FlowHub.Traffic.Contracts;

/// <summary>
/// AGV のシリアルナンバー。AGV を、これだけで見分ける（これまでの「AGV の ID」の代わり。docs/domain/works.md「シリアルナンバー（装置、ステーション、ローダー、AGV）」）。
/// 決まった形は、大文字のアルファベット2文字と数字4桁だが、形が違っても受け付ける（空のものだけ断る）。AGV では、先頭の2文字に意味を持たせない。
/// </summary>
public sealed record AgvSerialNumber
{
    public AgvSerialNumber(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    public override string ToString() => Value;
}
