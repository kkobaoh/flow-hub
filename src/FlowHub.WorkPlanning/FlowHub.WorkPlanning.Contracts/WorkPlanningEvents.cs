using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Dispatching.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.WorkPlanning.Contracts;

/// <summary>ワークの搬送計画が頼む搬送の決まりごと。</summary>
public static class WorkTransports
{
    /// <summary>ワークの搬送を頼むときの要求元（ワークの管理の決まりと同じ）。この要求元の搬送のイベントだけを扱う。</summary>
    public const string Requester = WorkTransportRequests.Requester;
}

/// <summary>
/// ワークの搬送を頼んだ。どこから・どこへ、なぜそう選んだか（距離、運ぶ先が知らせた時刻）を残す（ログに出すだけで、画面では知らせない。基本の原則5）。
/// </summary>
/// <param name="From">運ぶもとの受け渡しの相手（<c>loader:LD0001</c> など。文にするのは購読者）。</param>
/// <param name="To">運ぶ先の受け渡しの相手。</param>
/// <param name="DistanceMillimeters">運ぶもとから運ぶ先までの距離（選んだわけ。受け入れできる運ぶ先のうち一番近い）。</param>
/// <param name="PulledAt">運ぶ先が、受け入れできると知らせた時刻（選んだわけ）。</param>
public sealed record WorkTransportRequested(
    EventMetadata Metadata, WorkId Work, TransportId Transport, string From, string To, int DistanceMillimeters, DateTimeOffset PulledAt) : IIntegrationEvent;

/// <summary>ワークの搬送を頼めずに待っている（待ち始めたときに1回。基本の原則5）。</summary>
public sealed record WorkTransportWaiting(EventMetadata Metadata, WorkId Work, WorkTransportWaitingReason Reason) : IIntegrationEvent;

/// <summary>ワークの搬送を頼めないわけ（受け入れできる運ぶ先がないだけのふつうの待ちは、知らせない）。</summary>
public enum WorkTransportWaitingReason
{
    /// <summary>その形のワークを運ぶキャリアの種類を、まだ決めていない。</summary>
    CarrierNotSet,

    /// <summary>受け入れできる運ぶ先はあるが、どれも行けない。</summary>
    DestinationsUnreachable,

    /// <summary>ワークのいる場所か運ぶ先（装置、ローダー）が、登録にない（受け渡しパネルがわからない）。</summary>
    PlaceNotRegistered,
}
