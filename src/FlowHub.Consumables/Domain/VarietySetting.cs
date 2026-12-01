using FlowHub.Consumables.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>品種の設定：属する加工の種類と、優先度。</summary>
internal sealed record VarietySetting(ProcessTypeId ProcessType, VarietyPriority Priority);
