using System.Security.Cryptography;
using System.Text;

namespace FlowHub.Gateway.HostSystem;

/// <summary>
/// 上位からの HTTP の窓口を守るキー（docs/host-protocol.md「認証」）。上位は、キーを HTTP のヘッダーに付けて送る。
/// 比べるのは、時間が一定の比較（キーの中身を、かかった時間から推し量られないため）。キーの中身は、文字に直しても出さない（ログに出さないため）。
/// </summary>
public sealed class HostAccessKey
{
    /// <summary>設定したキーのハッシュ（設定していなければ空。どのキーとも合わない）。長さをそろえて比べるために、ハッシュで持つ。</summary>
    private readonly byte[] _hash;

    private HostAccessKey(byte[] hash)
    {
        _hash = hash;
    }

    /// <summary>キーを設定していない（どのキーも合わない。窓口は、すべて断る）。</summary>
    public static HostAccessKey NotConfigured { get; } = new([]);

    /// <summary>設定したキー。</summary>
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public static HostAccessKey Of(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new HostAccessKey(Hash(key));
    }

    /// <summary>キーを設定しているか。</summary>
    public bool IsConfigured => _hash.Length > 0;

    /// <summary>送ってきたキーが、設定したキーと合うか（ヘッダーがなければ null）。</summary>
    public bool Matches(string? presented) =>
        presented is not null && IsConfigured &&CryptographicOperations.FixedTimeEquals(Hash(presented), _hash);

    /// <summary>キーの中身は出さない。</summary>
    public override string ToString() => _hash.Length > 0 ? "（設定したキー）" : "（キーを設定していない）";

    private static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));
}
