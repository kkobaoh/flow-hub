using FlowHub.BuildingBlocks;
using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Contracts;
using FlowHub.HostLink.Contracts;
using FlowHub.ToolPlanning.Application;
using FlowHub.ToolPlanning.Contracts;
using FlowHub.WorkPlanning.Application;
using FlowHub.Works.Contracts;

namespace FlowHub.Api.Composition;

// 搬送計画（何をどこへ運ぶかを、このシステムが決める部分）を、組み立てに組み込むかどうか。
// その種類（ワーク、消耗品）の上位システムとの連携のモードが「インテグレーテッド」のときだけ組み込む
// （docs/domain/host-link.md「上位システムとの連携のモード（スタンダード、コネクテッド、インテグレーテッド）」）。
// 組み込まないときの差し替え（画面の様子の読み元、購読の登録、画面の操作の窓口）を、型で表す。
// 今は、ワークはスタンダードとコネクテッドを選べる（組み込まない）。消耗品は、スタンダードもコネクテッドも起動のときに止めるので（HostLinkModeCheck）、組み込まない道は通らない。

/// <summary>消耗品の搬送計画（自動供給）を、組み立てに組み込むかどうか。</summary>
internal abstract class ToolPlanningPart : IDisposable
{
    /// <summary>消耗品の搬送のモードが「インテグレーテッド」のときだけ、搬送計画を作って組み込む。</summary>
    /// <param name="create">搬送計画を作る（組み込むときだけ呼ぶ）。</param>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値のモードのとき。</exception>
    public static ToolPlanningPart For(HostLinkMode consumableMode, Func<ToolPlanningService> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        return consumableMode switch
        {
            HostLinkMode.Integrated => new BuiltIn(create()),
            HostLinkMode.Standard or HostLinkMode.Connected => new LeftToHost(),
            _ => throw new ArgumentOutOfRangeException(nameof(consumableMode), consumableMode, "決めていない値のモードです。"),
        };
    }

    /// <summary>頼んだ搬送の中身（画面の搬送の一覧と、消耗品の一覧に出す）。</summary>
    public abstract IReadOnlyDictionary<TransportId, TransportDescription> DescribeTransports();

    /// <summary>搬送計画が購読するイベントを登録する。</summary>
    public abstract void Subscribe(EventSubscriptions subscriptions);

    /// <summary>消耗品の画面の操作の窓口を開く。</summary>
    public abstract void MapEndpoints(IEndpointRouteBuilder endpoints, ConsumablesService consumables, ILogger logger);

    public abstract void Dispose();

    /// <summary>組み込む（インテグレーテッド：このシステムの自動供給）。</summary>
    public sealed class BuiltIn(ToolPlanningService service) : ToolPlanningPart
    {
        public override IReadOnlyDictionary<TransportId, TransportDescription> DescribeTransports() => service.DescribeTransports();

        public override void Subscribe(EventSubscriptions subscriptions) => ToolPlanningSubscriptions.Register(subscriptions, service);

        public override void MapEndpoints(IEndpointRouteBuilder endpoints, ConsumablesService consumables, ILogger logger) =>
            endpoints.MapConsumableEndpoints(consumables, service, logger);

        public override void Dispose() => service.Dispose();
    }

    /// <summary>
    /// 組み込まない（上位と連携する：何を運ぶかは上位が決める）。このシステムが頼んだ消耗品の搬送はないので、出す中身は空で、購読もしない。
    /// </summary>
    /// <remarks>
    /// 消耗品の画面の操作の窓口（ストッカーの設定、出庫、指定、手入力など）は、搬送計画を通るので、今は開かない。
    /// 上位と連携するときに残す現場の操作（所在を直すなど）をどこで受けるかは、スタンダードを作るときに決める。
    /// </remarks>
    public sealed class LeftToHost : ToolPlanningPart
    {
        public override IReadOnlyDictionary<TransportId, TransportDescription> DescribeTransports() => new Dictionary<TransportId, TransportDescription>();

        public override void Subscribe(EventSubscriptions subscriptions)
        {
            // 搬送計画がないので、購読するものがない
        }

        public override void MapEndpoints(IEndpointRouteBuilder endpoints, ConsumablesService consumables, ILogger logger)
        {
            // 搬送計画を通る窓口は開かない（上の remarks）
        }

        public override void Dispose()
        {
            // 持っているものがない
        }
    }
}

/// <summary>ワークの搬送計画（運ぶ先と運ぶワークを、このシステムが選ぶ）を、組み立てに組み込むかどうか。</summary>
internal abstract class WorkPlanningPart : IDisposable
{
    /// <summary>ワークの搬送のモードが「インテグレーテッド」のときだけ、搬送計画を作って組み込む。</summary>
    /// <param name="create">搬送計画を作る（組み込むときだけ呼ぶ）。</param>
    /// <exception cref="ArgumentOutOfRangeException">決めていない値のモードのとき。</exception>
    public static WorkPlanningPart For(HostLinkMode workMode, Func<WorkPlanningService> create)
    {
        ArgumentNullException.ThrowIfNull(create);
        return workMode switch
        {
            HostLinkMode.Integrated => new BuiltIn(create()),
            HostLinkMode.Standard or HostLinkMode.Connected => new LeftToHost(),
            _ => throw new ArgumentOutOfRangeException(nameof(workMode), workMode, "決めていない値のモードです。"),
        };
    }

    /// <summary>頼んだ搬送と、運んでいるワーク（変わらない内部の番号。画面の AGV の一覧に出す）。</summary>
    public abstract IReadOnlyDictionary<TransportId, WorkNumber> ActiveTrips();

    /// <summary>搬送計画が購読するイベントを登録する。</summary>
    public abstract void Subscribe(EventSubscriptions subscriptions);

    public abstract void Dispose();

    /// <summary>組み込む（インテグレーテッド：このシステムが、運ぶ先と運ぶワークを選ぶ）。</summary>
    public sealed class BuiltIn(WorkPlanningService service) : WorkPlanningPart
    {
        public override IReadOnlyDictionary<TransportId, WorkNumber> ActiveTrips() => service.ActiveTrips();

        public override void Subscribe(EventSubscriptions subscriptions) => WorkPlanningSubscriptions.Register(subscriptions, service);

        public override void Dispose() => service.Dispose();
    }

    /// <summary>
    /// 組み込まない（上位と連携する：運ぶ先と運ぶワークは上位が決める）。このシステムが頼んだワークの搬送はないので、出す中身は空で、購読もしない。
    /// </summary>
    public sealed class LeftToHost : WorkPlanningPart
    {
        public override IReadOnlyDictionary<TransportId, WorkNumber> ActiveTrips() => new Dictionary<TransportId, WorkNumber>();

        public override void Subscribe(EventSubscriptions subscriptions)
        {
            // 搬送計画がないので、購読するものがない
        }

        public override void Dispose()
        {
            // 持っているものがない
        }
    }
}
