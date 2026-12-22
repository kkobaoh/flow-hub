using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Domain;

/// <summary>装置を加える・変えるときの、装置の種類の入れ方。</summary>
internal abstract record KindInput;

/// <summary>装置の種類を入れた。</summary>
internal sealed record KindGiven(DeviceKind Kind) : KindInput;

/// <summary>装置の種類を入れていない（加えるときは既定の値にし、変えるときは今のままにする）。</summary>
internal sealed record KindNotGiven : KindInput;

/// <summary>装置を加えるときの、装置の種類の決め方。</summary>
internal static class DeviceKinds
{
    /// <summary>
    /// 入れた装置の種類があれば、それ。なければ、シリアルナンバーの先頭の2文字（既定の値）。
    /// 形が違って既定の値もなければ、入れていないまま返す（加えられない）。
    /// </summary>
    public static KindInput Resolve(KindInput input, DeviceSerialNumber device) => input switch
    {
        KindGiven given => given,
        KindNotGiven => DeviceKind.DefaultFor(device) switch
        {
            DefaultDeviceKind { Kind: var kind } => new KindGiven(kind),
            NoDefaultDeviceKind => new KindNotGiven(),
            var other => throw new InvalidOperationException($"想定していない既定の値の種類です：{other}"),
        },
        _ => throw new InvalidOperationException($"想定していない装置の種類の入れ方です：{input}"),
    };
}

/// <summary>装置の登録（Equipment）の結果を、構成を変える頼みの結果に読み替える。</summary>
internal static class DeviceRegistrations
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
