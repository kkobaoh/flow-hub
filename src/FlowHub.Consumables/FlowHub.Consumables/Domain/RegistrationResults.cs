using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>装置とステーションの登録（Equipment）の結果を、構成を変える頼みの結果に読み替える。</summary>
internal static class RegistrationResults
{
    /// <summary>断ったときの結果。保存できていれば null（この中だけで、断っていないことを表す）。</summary>
    public static ConfigurationChangeResult? Refusal(RegistrationResult result) => result switch
    {
        RegistrationResult.Saved => null,
        RegistrationResult.AlreadyRegistered => ConfigurationChangeResult.AlreadyRegistered,
        RegistrationResult.NotFound => ConfigurationChangeResult.NotFound,
        RegistrationResult.PanelUnavailable => ConfigurationChangeResult.PanelUnavailable,
        RegistrationResult.InUse => ConfigurationChangeResult.InUse,
        RegistrationResult.KindConflict => ConfigurationChangeResult.KindConflict,
        RegistrationResult.TransferInProgress => ConfigurationChangeResult.TransferInProgress,
        _ => throw new InvalidOperationException($"想定していない装置の登録の結果です：{result}"),
    };
}
