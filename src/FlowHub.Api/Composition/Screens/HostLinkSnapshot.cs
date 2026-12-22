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

    /// <summary>
    /// ワークのインテグレーテッドで、上位とつないでいるか（セルとしての窓口がある。docs/domain/host-link.md「インテグレーテッドで上位と通信する（1台の装置として）」）。
    /// </summary>
    public bool WorkHostLinked { get; init; }

    /// <summary>今の運転状態と、だれが止めたか（上位とつなぐインテグレーテッドでなければ、止めるのは人だけ）。</summary>
    public HostOperationHold Hold { get; init; } = HostOperationHold.StoppedByPerson;

    /// <summary>連携の判定（画面は、モードを自分で比べずに、この判定を使う）。</summary>
    private HostLinkProfile Profile => new(Modes, WorkHostLinked);

    /// <summary>画面へ送る形（番号を付ける）。</summary>
    public HostLinkSnapshot ToSnapshot(long version)
    {
        var profile = Profile;
        return new(version, ModeText(Modes.Work), ModeText(Modes.Consumable), ConnectionText(Connection))
        {
            WorkHost = WorkHostText(WorkHostLinked),
            StoppedBy = StoppedByText(),
            WorkLinked = profile.WorkLinked,
            ConsumableLinked = profile.ConsumableLinked,
            WorkCellLinked = profile.WorkCellLinked,
            SendsReports = profile.SendsReports,
        };
    }

    /// <summary>HTTP の <c>GET /system/host-link</c> で返す形（番号は付けない）。</summary>
    public HostLinkStatus ToStatus()
    {
        var profile = Profile;
        return new(ModeText(Modes.Work), ModeText(Modes.Consumable), ConnectionText(Connection))
        {
            WorkHost = WorkHostText(WorkHostLinked),
            StoppedBy = StoppedByText(),
            WorkLinked = profile.WorkLinked,
            ConsumableLinked = profile.ConsumableLinked,
            WorkCellLinked = profile.WorkCellLinked,
            SendsReports = profile.SendsReports,
        };
    }

    private static string WorkHostText(bool linked) => linked ? "linked" : "none";

    /// <summary>
    /// だれが止めたかを、画面へ送る言葉にする。送るのは、上位とつなぐインテグレーテッドのときだけ（上位からも止められるのは、そのときだけ）。
    /// ほかのときは、止めるのは人だけなので、送らない（<c>none</c>）。
    /// </summary>
    private string StoppedByText() => (WorkHostLinked, Hold) switch
    {
        (false, HostOperationHold.Running or HostOperationHold.StoppedByPerson or HostOperationHold.StoppedByHost) => "none",
        (true, HostOperationHold.Running) => "none",
        (true, HostOperationHold.StoppedByPerson) => "screen",
        (true, HostOperationHold.StoppedByHost) => "host",
        _ => throw new InvalidOperationException($"知らない運転状態です（{Hold}）。"),
    };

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
/// 上位との通信の様子。<c>"notLinked"</c>（上位と連携していない）、<c>"connected"</c>（届いている。起動してすぐの、まだわからないあいだも）、<c>"disconnected"</c>（切れている）。
/// </param>
internal sealed record HostLinkSnapshot(long Version, string WorkMode, string ConsumableMode, string HostConnection)
{
    /// <summary>
    /// ワークのインテグレーテッドで、上位とつないでいるか。<c>"none"</c>（つないでいない。ほかのモードのときも）か <c>"linked"</c>（つないでいる。セルとしての窓口がある）。
    /// </summary>
    public string WorkHost { get; init; } = "none";

    /// <summary>
    /// 運転を止めたのは、だれか（上位とつなぐインテグレーテッドのときだけ送る）。<c>"none"</c>（スタートしている。または、上位とつなぐインテグレーテッドでないので、送らない）、
    /// <c>"screen"</c>（人が画面で止めた。起動のときの停止も。上位からは、スタートできない）、<c>"host"</c>（上位が止めた）。
    /// </summary>
    public string StoppedBy { get; init; } = "none";

    /// <summary>ワークの搬送が上位と連携しているか（スタンダードかコネクテッド。画面は、ワークの上位の役割の画面と操作を出さない）。<see cref="HostLinkProfile.WorkLinked"/>。</summary>
    public bool WorkLinked { get; init; }

    /// <summary>消耗品の搬送が上位と連携しているか（画面は、消耗品の上位の役割の画面と操作を出さない）。<see cref="HostLinkProfile.ConsumableLinked"/>。</summary>
    public bool ConsumableLinked { get; init; }

    /// <summary>ワークのインテグレーテッドで、上位とつないでいるか（<see cref="WorkHost"/> の <c>linked</c> と同じ）。<see cref="HostLinkProfile.WorkCellLinked"/>。</summary>
    public bool WorkCellLinked { get; init; }

    /// <summary>上位とやり取りして報告を送るか（どれかが連携しているか、つないでいる。画面は、頭にモードを出す）。<see cref="HostLinkProfile.SendsReports"/>。</summary>
    public bool SendsReports { get; init; }
}

/// <summary>HTTP の <c>GET /system/host-link</c> で返す、上位システムとの連携の様子（中身は <see cref="HostLinkSnapshot"/> と同じ。番号はない）。</summary>
internal sealed record HostLinkStatus(string WorkMode, string ConsumableMode, string HostConnection)
{
    /// <summary><see cref="HostLinkSnapshot.WorkHost"/> と同じ。</summary>
    public string WorkHost { get; init; } = "none";

    /// <summary><see cref="HostLinkSnapshot.StoppedBy"/> と同じ。</summary>
    public string StoppedBy { get; init; } = "none";

    /// <summary><see cref="HostLinkSnapshot.WorkLinked"/> と同じ。</summary>
    public bool WorkLinked { get; init; }

    /// <summary><see cref="HostLinkSnapshot.ConsumableLinked"/> と同じ。</summary>
    public bool ConsumableLinked { get; init; }

    /// <summary><see cref="HostLinkSnapshot.WorkCellLinked"/> と同じ。</summary>
    public bool WorkCellLinked { get; init; }

    /// <summary><see cref="HostLinkSnapshot.SendsReports"/> と同じ。</summary>
    public bool SendsReports { get; init; }
}
