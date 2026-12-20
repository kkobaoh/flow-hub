using FlowHub.Consumables;
using FlowHub.Consumables.Contracts;
using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;

namespace FlowHub.Api.Composition.Screens;

/// <summary>
/// 画面へ送る様子の種類の一覧（送る名前、読み元、送る形、比べ方）。様子の種類を足すときは、ここに1行と、<see cref="ScreenSources"/> の読み元を足す。
/// </summary>
/// <remarks>並びは、読む順で、今の様子（<see cref="ScreenFeed.Current"/>）を返す順。</remarks>
internal static class ScreenTopics
{
    public static IReadOnlyList<IScreenTopic> From(ScreenSources sources)
    {
        ArgumentNullException.ThrowIfNull(sources);

        return
        [
            new ScreenTopic<string>(ScreenFeed.SystemStatusMethod, () => RunText(sources.IsRunning()), (version, state) => new SystemStatusSnapshot(version, state), StringComparer.Ordinal),
            new ScreenTopic<IReadOnlyList<AgvSnapshot>>(ScreenFeed.AgvsMethod, sources.Agvs, (version, list) => new AgvsSnapshot(version, list), ListComparer<AgvSnapshot>.Instance),
            new ScreenTopic<IReadOnlyList<Notice>>(ScreenFeed.MessagesMethod, sources.Notices, ToMessages, NoticeListComparer.Instance),
            new ScreenTopic<ScreenMapState>(ScreenFeed.MapMethod, sources.Map, (version, state) => state.ToSnapshot(version), MapComparer.Instance),
            new ScreenTopic<EquipmentScreenState>(ScreenFeed.EquipmentMethod, sources.EquipmentState ?? (() => new EquipmentScreenState(sources.Equipment(), TabRevisions.Empty)), EquipmentStatusSnapshot.From, StatusesComparer.Instance),
            new ScreenTopic<IReadOnlyList<TransportSnapshot>>(ScreenFeed.TransportsMethod, sources.Transports, (version, list) => new TransportsSnapshot(version, list), ListComparer<TransportSnapshot>.Instance),
            new ScreenTopic<IReadOnlyList<ConsumableSnapshot>>(ScreenFeed.ConsumablesMethod, sources.Consumables, (version, list) => new ConsumablesSnapshot(version, list), ListComparer<ConsumableSnapshot>.Instance),
            new ScreenTopic<FleetScreenState>(ScreenFeed.FleetMethod, sources.Fleet, FleetSnapshot.From, EqualityComparer<FleetScreenState>.Default),
            new ScreenTopic<ScreenConfiguration>(ScreenFeed.ConfigurationMethod, sources.Configuration, ConfigurationSnapshot.From, EqualityComparer<ScreenConfiguration>.Default),
            new ScreenTopic<WorksScreenState>(ScreenFeed.WorksMethod, sources.Works, WorksSnapshot.From, EqualityComparer<WorksScreenState>.Default),
            new ScreenTopic<HostLinkScreenState>(ScreenFeed.HostLinkMethod, sources.HostLink, (version, state) => state.ToSnapshot(version), EqualityComparer<HostLinkScreenState>.Default),
            new ScreenTopic<HostWorkWatchState>(ScreenFeed.WorkWatchMethod, sources.WorkWatch, (version, state) => state.ToSnapshot(version), EqualityComparer<HostWorkWatchState>.Default),
            new ScreenTopic<IReadOnlyList<ContainerSnapshot>>(ScreenFeed.ContainersMethod, sources.Containers, (version, list) => new ContainersSnapshot(version, list), ListComparer<ContainerSnapshot>.Instance),
        ];
    }

    private static string RunText(bool running) => running ? "started" : "stopped";

    private static MessagesSnapshot ToMessages(long version, IReadOnlyList<Notice> notices) =>
        new(version, [.. notices.Select(MessageSnapshot.From)]);

    /// <summary>並び（AGV の様子、搬送の一覧、消耗品ごとの記録）を、中身で比べる。</summary>
    private sealed class ListComparer<T> : IEqualityComparer<IReadOnlyList<T>>
    {
        public static readonly ListComparer<T> Instance = new();

        public bool Equals(IReadOnlyList<T>? x, IReadOnlyList<T>? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null && x.SequenceEqual(y));

        public int GetHashCode(IReadOnlyList<T> obj) => obj.Count;
    }

    /// <summary>装置とステーションの様子を、中身で比べる。</summary>
    private sealed class StatusesComparer : IEqualityComparer<EquipmentScreenState>
    {
        public static readonly StatusesComparer Instance = new();

        public bool Equals(EquipmentScreenState? x, EquipmentScreenState? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null && x.Revisions == y.Revisions
                && x.Statuses.Devices.SequenceEqual(y.Statuses.Devices) && x.Statuses.Stations.SequenceEqual(y.Statuses.Stations) && x.Statuses.Varieties.SequenceEqual(y.Statuses.Varieties));

        public int GetHashCode(EquipmentScreenState obj) => obj.Statuses.Devices.Count;
    }

    /// <summary>マップの様子を比べる（版と、装置とステーションが同じなら同じ）。</summary>
    private sealed class MapComparer : IEqualityComparer<ScreenMapState>
    {
        public static readonly MapComparer Instance = new();

        public bool Equals(ScreenMapState? x, ScreenMapState? y) => ReferenceEquals(x, y) || (x is not null && y is not null && x.SameAs(y));

        public int GetHashCode(ScreenMapState obj) => obj.MapVersion;
    }

    /// <summary>メッセージの並びを比べる（知らせは変わらないので、番号の並びが同じなら同じ）。</summary>
    private sealed class NoticeListComparer : IEqualityComparer<IReadOnlyList<Notice>>
    {
        public static readonly NoticeListComparer Instance = new();

        public bool Equals(IReadOnlyList<Notice>? x, IReadOnlyList<Notice>? y) =>
            ReferenceEquals(x, y) || (x is not null && y is not null && x.Select(n => n.Sequence).SequenceEqual(y.Select(n => n.Sequence)));

        public int GetHashCode(IReadOnlyList<Notice> obj) => obj.Count;
    }
}
