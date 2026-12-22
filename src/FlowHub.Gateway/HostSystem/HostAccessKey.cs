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

    /// <summary>入れ替えのあいだだけ受け付ける、前のキーのハッシュ（なければ空）。</summary>
    private readonly byte[] _previous;

    private HostAccessKey(byte[] hash, byte[] previous)
    {
        _hash = hash;
        _previous = previous;
    }

    /// <summary>キーを設定していない（どのキーも合わない。窓口は、すべて断る）。</summary>
    public static HostAccessKey NotConfigured { get; } = new([], []);

    /// <summary>設定したキー。</summary>
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public static HostAccessKey Of(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        return new HostAccessKey(Hash(key), []);
    }

    /// <summary>
    /// 前のキーも受け付けるようにしたもの。上位とのキーを、つながったまま入れ替えるために使う（docs/service.md「上位とのキーを入れ替える」）。
    /// </summary>
    /// <exception cref="ArgumentException">空か、空白だけのとき。</exception>
    public HostAccessKey AlsoAccepting(string previous)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(previous);
        return new HostAccessKey(_hash, Hash(previous));
    }

    /// <summary>キーを設定しているか。</summary>
    public bool IsConfigured => _hash.Length > 0;

    /// <summary>送ってきたキーが、設定したキーか、入れ替えのあいだの前のキーと合うか（ヘッダーがなければ null）。</summary>
    public bool Matches(string? presented) => presented is not null && IsConfigured && (IsSame(presented, _hash) || IsPrevious(presented));

    /// <summary>送ってきたキーが、今のキーではなく、前のキーか（上位が、まだ入れ替えていない）。</summary>
    public bool IsPrevious(string? presented) =>
        presented is not null && IsConfigured && !IsSame(presented, _hash) && IsSame(presented, _previous);

    private static bool IsSame(string presented, byte[] hash) => hash.Length > 0 && CryptographicOperations.FixedTimeEquals(Hash(presented), hash);

    /// <summary>キーの中身は出さない。</summary>
    public override string ToString() => _hash.Length > 0 ? "（設定したキー）" : "（キーを設定していない）";

    private static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));
}
