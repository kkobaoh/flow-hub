using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>品種の設定：属する消耗品の種類。</summary>
internal sealed record VarietySetting(ConsumableKind Kind);
