using System.Diagnostics.CodeAnalysis;
using FlowHub.Identity.Contracts;

namespace FlowHub.Identity.Domain;

internal sealed record UserId
{
    // 既存画面の String.trim() と同じ空白を取り除く。
    private const string TrimCharacters = "\t\n\v\f\r \u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000\ufeff";

    public UserId(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        Value = Normalize(input) ?? throw new ArgumentException("空の ID と初期設定専用の setup はユーザーに登録できません。", nameof(input));
    }

    /// <summary>利用者の ID として使える入力なら作る（空か、初期設定専用の setup なら false。業務の断りとして使う）。</summary>
    public static bool TryCreate(string? input, [NotNullWhen(true)] out UserId? id)
    {
        id = input is not null && Normalize(input) is not null ? new UserId(input) : null;
        return id is not null;
    }

    /// <summary>前後の空白を除いた ID。使えなければ null。</summary>
    private static string? Normalize(string input)
    {
        var value = input.AsSpan().Trim(TrimCharacters).ToString();
        return value.Length == 0 || value == "setup" ? null : value;
    }

    public string Value { get; }
}
