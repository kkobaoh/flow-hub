using FlowHub.HostLink.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// 画面の頭に出す、上位システムとの連携の様子の読み元（docs/domain/host-link.md「上位と連携するときの画面」）：今のモード（ワークと消耗品それぞれ）と、上位との通信が切れているか。
/// </summary>
/// <param name="Modes">種類ごとのモード（起動のときの設定で決まり、動いているあいだは変わらない）。</param>
/// <param name="Connection">上位との通信の様子（上位と連携していなければ「連携していない」）。</param>
internal sealed record HostLinkScreenState(HostLinkModes Modes, HostConnectionState Connection)
{
    /// <summary>どの種類も、上位と連携していない。</summary>
    public static HostLinkScreenState NotLinked { get; } = new(new HostLinkModes(HostLinkMode.Integrated, HostLinkMode.Integrated), HostConnectionState.NotLinked);

    /// <summary>画面へ送る形（番号を付ける）。</summary>
    public HostLinkSnapshot ToSnapshot(long version) => new(version, ModeText(Modes.Work), ModeText(Modes.Consumable), ConnectionText(Connection));

    /// <summary>HTTP の <c>GET /system/host-link</c> で返す形（番号は付けない）。</summary>
    public HostLinkStatus ToStatus() => new(ModeText(Modes.Work), ModeText(Modes.Consumable), ConnectionText(Connection));

    private static string ModeText(HostLinkMode mode) => mode switch
    {
        HostLinkMode.Integrated => "integrated",
        HostLinkMode.Standard => "standard",
        HostLinkMode.Connected => "connected",
        _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, "知らないモードです。"),
    };

    private static string ConnectionText(HostConnectionState connection) => connection switch
    {
        HostConnectionState.NotLinked => "notLinked",
        HostConnectionState.Connected => "connected",
        HostConnectionState.Disconnected => "disconnected",
        _ => throw new ArgumentOutOfRangeException(nameof(connection), connection, "知らない、上位との通信の様子です。"),
    };
}

/// <summary>
/// 画面へ送る、上位システムとの連携の様子。変わるたびに番号を進め、画面は古い番号の様子を捨てる。
/// </summary>
/// <param name="Version">様子の番号。1から始まり、変わるたびに1つ進む。</param>
/// <param name="WorkMode">ワークの搬送のモード。<c>"standard"</c>（スタンダード）、<c>"connected"</c>（コネクテッド）、<c>"integrated"</c>（インテグレーテッド）。</param>
/// <param name="ConsumableMode">消耗品の搬送のモード。値は <paramref name="WorkMode"/> と同じ。</param>
/// <param name="HostConnection">
/// 上位との通信の様子。<c>"notLinked"</c>（上位と連携していない）、<c>"connected"</c>（届いている）、<c>"disconnected"</c>（切れている）。
/// </param>
internal sealed record HostLinkSnapshot(long Version, string WorkMode, string ConsumableMode, string HostConnection);

/// <summary>HTTP の <c>GET /system/host-link</c> で返す、上位システムとの連携の様子（中身は <see cref="HostLinkSnapshot"/> と同じ。番号はない）。</summary>
internal sealed record HostLinkStatus(string WorkMode, string ConsumableMode, string HostConnection);
