using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 構成を変えた結果（ロックの中で決め、ロックの外の後始末に渡す）。
/// ふつうは、呼んだ側へ返す結果だけ。装置の登録（Equipment）と消耗品の設定がずれたまま残ったときは、そのずれと失敗を持つ。
/// </summary>
internal abstract record ConfigurationOutcome
{
    private protected ConfigurationOutcome()
    {
    }

    public static implicit operator ConfigurationOutcome(ConfigurationChangeResult result) => FromConfigurationChangeResult(result);

    public static ConfigurationOutcome FromConfigurationChangeResult(ConfigurationChangeResult result) => new ConfigurationFinished(result);
}

/// <summary>変え終えた（断ったときも含む）。</summary>
internal sealed record ConfigurationFinished(ConfigurationChangeResult Result) : ConfigurationOutcome;

/// <summary>
/// 受け渡す相手の登録（Equipment）と消耗品の設定が、ずれたまま残った。後始末で知らせてから、<paramref name="Failure"/> を呼んだ側へ伝える。
/// </summary>
/// <param name="Divergence">ずれ方。</param>
/// <param name="Failure">呼んだ側へ伝える失敗。</param>
/// <param name="ConsumablesChanged">消耗品の管理の状態は変わったか（変わったら、在庫が変わったことも知らせる）。</param>
internal abstract record RegistrationDiverged(RegistrationDivergence Divergence, Exception Failure, bool ConsumablesChanged) : ConfigurationOutcome;

/// <summary>装置の登録がずれた。</summary>
internal sealed record DeviceRegistrationLeft(DeviceSerialNumber Device, RegistrationDivergence Divergence, Exception Failure, bool ConsumablesChanged)
    : RegistrationDiverged(Divergence, Failure, ConsumablesChanged);

/// <summary>ステーションの登録がずれた。</summary>
internal sealed record StationRegistrationLeft(StationSerialNumber Station, RegistrationDivergence Divergence, Exception Failure, bool ConsumablesChanged)
    : RegistrationDiverged(Divergence, Failure, ConsumablesChanged);
