using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// 画面へ送る様子の読み元。
/// </summary>
/// <param name="IsRunning">運転状態がスタートか。</param>
/// <param name="Agvs">すべての AGV の今の様子（ID の順）。</param>
/// <param name="Notices">残しているメッセージ（新しい順）。</param>
/// <param name="Map">公開中のマップと、その上に描く装置とステーション。</param>
/// <param name="Equipment">装置とステーションの様子（気をつけること、ストッカー、在庫）。</param>
/// <param name="Transports">搬送の一覧（番号の順）。</param>
/// <param name="Consumables">すべての消耗品の記録（ID の順）。</param>
/// <param name="Fleet">AGV と AGV の種類の登録。</param>
/// <param name="Configuration">消耗品の構成（加工の種類と品種）。</param>
/// <param name="Works">ワークの一覧と、指定に使うレシピとサイズ。</param>
internal sealed record ScreenSources(
    Func<bool> IsRunning,
    Func<IReadOnlyList<AgvSnapshot>> Agvs,
    Func<IReadOnlyList<Notice>> Notices,
    Func<ScreenMapState> Map,
    Func<ConsumablesStatuses> Equipment,
    Func<IReadOnlyList<TransportSnapshot>> Transports,
    Func<IReadOnlyList<ConsumableSnapshot>> Consumables,
    Func<FleetScreenState> Fleet,
    Func<ScreenConfiguration> Configuration,
    Func<WorksScreenState> Works)
{
    /// <summary>上位システムとの連携の様子（今のモードと、上位との通信が切れているか）。つながなければ、どの種類も連携していない。</summary>
    public Func<HostLinkScreenState> HostLink { get; init; } = () => HostLinkScreenState.NotLinked;

    /// <summary>
    /// 装置とステーションの様子と、ストッカーの設定の版（<see cref="SettingsRevisions"/>）を、そろえて読む。つながなければ、装置の様子だけ（版なし）。
    /// </summary>
    public Func<EquipmentScreenState>? EquipmentState { get; init; }

    /// <summary>ワークのコネクテッドの見える化（装置とローダーの様子、待たせている頼み）。つながなければ、何もない。</summary>
    public Func<HostWorkWatchState> WorkWatch { get; init; } = () => HostWorkWatchState.Nothing;

    /// <summary>消耗品の入れ物の一覧（消耗品のスタンダード。ID の順）。つながなければ、ない。</summary>
    public Func<IReadOnlyList<ContainerSnapshot>> Containers { get; init; } = () => [];
}

/// <summary>画面へ送るもの（受け取る名前と、中身）。</summary>
internal sealed record ScreenMessage(string Method, object Payload);

/// <summary>
/// 画面へ送る様子を持つ。様子の種類（運転状態、AGV、メッセージ、マップ、装置とステーション）ごとに番号を付け、変わったら番号を進めて、つないでいるすべての画面へ丸ごと送る。
/// </summary>
/// <remarks>
/// 様子の種類の一覧は <see cref="ScreenTopics"/> にあり、どの処理も一覧の順に回す。
/// 様子は、処理のあと（<see cref="FlowHubSystem"/> の後始末）に読み直して、変わったときだけ送る。
/// 読み元（交通整理など）は、この lock の外で読む（lock の中から、ほかの集約の lock を取らないため）。
/// 読み始める前に番号札を取り、自分より後に読み始めたものがもう反映されていれば、自分の読んだ様子は捨てる
/// （後に読み始めたものは、それより前に終わった変化をすべて含んでいる。変化のあとには必ず読み直すので、最新は失われない）。
/// 送るのは lock の外で行う（送る順が入れ替わっても、画面は古い番号を捨てる）。
/// 送るのは画面ごとの送り口（<see cref="ScreenSender"/>）で、送り終えるのは待たない。送り口に渡せなかったときは、警告をログに残して続ける。
/// 画面は、次に変わったときか、つなぎ直したときに最新の様子を受け取る。
/// </remarks>
internal sealed partial class ScreenFeed(IScreenBroadcast broadcast, TimeProvider timeProvider, ILogger<ScreenFeed> logger)
{
    /// <summary>運転状態の様子を送るときの名前（画面の側も、この名前で受け取る）。</summary>
    public const string SystemStatusMethod = "systemStatus";

    /// <summary>AGV の様子を送るときの名前（画面の側も、この名前で受け取る）。</summary>
    public const string AgvsMethod = "agvs";

    /// <summary>メッセージの様子を送るときの名前（画面の側も、この名前で受け取る）。</summary>
    public const string MessagesMethod = "messages";

    /// <summary>マップの様子を送るときの名前（画面の側も、この名前で受け取る）。</summary>
    public const string MapMethod = "map";

    /// <summary>装置とステーションの様子を送るときの名前（画面の側も、この名前で受け取る）。</summary>
    public const string EquipmentMethod = "equipment";

    /// <summary>搬送の一覧を送るときの名前（画面の側も、この名前で受け取る）。</summary>
    public const string TransportsMethod = "transports";

    /// <summary>消耗品ごとの記録を送るときの名前（画面の側も、この名前で受け取る）。</summary>
    public const string ConsumablesMethod = "consumables";

    /// <summary>AGV と AGV の種類の登録を送るときの名前（画面の側も、この名前で受け取る）。</summary>
    public const string FleetMethod = "fleet";

    /// <summary>消耗品の構成を送るときの名前（画面の側も、この名前で受け取る）。</summary>
    public const string ConfigurationMethod = "configuration";

    /// <summary>ワークの一覧を送るときの名前（画面の側も、この名前で受け取る）。</summary>
    public const string WorksMethod = "works";

    /// <summary>上位システムとの連携の様子（今のモードと、上位との通信が切れているか）を送るときの名前（画面の側も、この名前で受け取る）。</summary>
    public const string HostLinkMethod = "hostLink";

    /// <summary>ワークのコネクテッドの見える化（装置とローダーの様子、待たせている頼み）を送るときの名前（画面の側も、この名前で受け取る）。</summary>
    public const string WorkWatchMethod = "workWatch";

    /// <summary>消耗品の入れ物の一覧（消耗品のスタンダード）を送るときの名前（画面の側も、この名前で受け取る）。</summary>
    public const string ContainersMethod = "containers";

    /// <summary>送るのを待つ長さ。</summary>
    private static readonly TimeSpan SendTimeout = TimeSpan.FromSeconds(5);

    private readonly Lock _lock = new();
    private ScreenSources? _sources;
    private IReadOnlyList<IScreenTopic> _topics = [];
    private long _issuedTickets;
    private long _appliedTicket;

    /// <summary>
    /// 様子の読み元をつなぐ。つないだときの様子を、それぞれ番号1にする（まだ送らない。画面は、つないだときに受け取る）。
    /// </summary>
    public void Attach(ScreenSources sources)
    {
        ArgumentNullException.ThrowIfNull(sources);

        // 読み元は lock の外で読む
        var topics = ScreenTopics.From(sources);
        var readings = ReadAll(topics);
        lock (_lock)
        {
            if (_sources is not null)
            {
                throw new InvalidOperationException("様子の読み元は、もうつないであります。");
            }

            _sources = sources;
            _topics = topics;
            foreach (var reading in readings)
            {
                reading.TryApply(out _);
            }
        }
    }

    /// <summary>今の様子（種類ごとに1つ）。つなぐ前は空。</summary>
    public IReadOnlyList<ScreenMessage> Current()
    {
        lock (_lock)
        {
            return [.. _topics.Select(topic => topic.Current)];
        }
    }

    /// <summary>
    /// 様子を読み直し、変わっていたものは番号を進めて、すべての画面へ送る。
    /// </summary>
    public async Task PublishIfChangedAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<IScreenTopic> topics;
        long ticket;
        lock (_lock)
        {
            if (_sources is null)
            {
                return; // まだつないでいない
            }

            topics = _topics;
            ticket = ++_issuedTickets;
        }

        // 読み元は lock の外で読む
        var readings = ReadAll(topics);

        List<ScreenMessage> changed = [];
        lock (_lock)
        {
            if (ticket < _appliedTicket)
            {
                return; // あとに読み始めたものが、もう反映されている（そちらの方が新しい）
            }

            _appliedTicket = ticket;
            foreach (var reading in readings)
            {
                if (reading.TryApply(out var message))
                {
                    changed.Add(message);
                }
            }
        }

        foreach (var message in changed)
        {
            await SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>すべての種類の読み元を、一覧の順に読む（lock の外で呼ぶ）。</summary>
    private static IScreenReading[] ReadAll(IReadOnlyList<IScreenTopic> topics) => [.. topics.Select(topic => topic.Read())];

    private async Task SendAsync(ScreenMessage message, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(SendTimeout, timeProvider);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await broadcast.SendAsync(message.Method, message.Payload, linked.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // 様子は進めたまま。画面は、次に変わったときか、つなぎ直したときに最新を受け取る
            LogSendFailed(logger, exception, message.Method);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "画面へ様子（{Method}）を送れませんでした。画面は、次に変わったときか、つなぎ直したときに最新を受け取ります。")]
    private static partial void LogSendFailed(ILogger logger, Exception exception, string method);
}
