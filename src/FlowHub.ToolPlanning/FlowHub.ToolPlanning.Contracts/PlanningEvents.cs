using FlowHub.BuildingBlocks.Contracts;

namespace FlowHub.ToolPlanning.Contracts;

/// <summary>
/// 搬送計画が、搬送かプレートを頼んだ。どこから・どこへ、なぜそう選んだか（ステーションの選び方、距離、そろうか、出したステーションか）と、
/// 往復のまとめ方を残す（ログに出すだけで、画面では知らせない。docs/design-checklist.md「判断の理由と用語」）。
/// </summary>
/// <param name="Decision">何を頼んだか（搬送 #12：ST0001 から AA0001 へ届ける など）。</param>
/// <param name="Reason">そう選んだわけ。</param>
public sealed record PlanningDecided(EventMetadata Metadata, string Decision, string Reason) : IIntegrationEvent;
