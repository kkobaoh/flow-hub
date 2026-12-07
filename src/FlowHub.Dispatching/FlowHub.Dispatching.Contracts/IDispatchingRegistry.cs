using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Dispatching.Contracts;

/// <summary>
/// 起動するときに配車へ登録する AGV（キャリアの種類と、充電の設定値）。
/// </summary>
public sealed record DispatchingAgvConfiguration(AgvSerialNumber Id, CarrierTypeId Carrier, int GoChargeBelowPercent, int ResumeAtPercent);

/// <summary>配車が持つ、AGV の種類の設定（充電に向かう値と、割り当てに戻す値）。</summary>
public sealed record DispatchingAgvTypeSettings(string Id, int GoChargeBelowPercent, int ResumeAtPercent);

/// <summary>配車に登録してある AGV と、使う AGV の種類とキャリアの種類。</summary>
public sealed record DispatchingAgvRegistration(AgvSerialNumber Id, string TypeId, CarrierTypeId Carrier);

/// <summary>AGV の種類を変える・消した結果。断ったときは、何も変えていない。</summary>
public enum AgvTypeChangeResult
{
    Changed,

    NotFound,

    /// <summary>その種類を使う AGV がある（消すとき）。</summary>
    InUse,
}

/// <summary>充電の設定値の既定値（システム全体の既定値を設定していないとき）。</summary>
public static class ChargingDefaults
{
    /// <summary>既定値を設定していないときの、充電に向かう値。</summary>
    public const int InitialGoChargeBelowPercent = 20;

    /// <summary>既定値を設定していないときの、割り当てに戻す値。</summary>
    public const int InitialResumeAtPercent = 80;
}

/// <summary>
/// 配車の登録（AGV の種類ごとの充電の設定値、システム全体の充電の既定値、AGV ごとのキャリアの種類）。
/// </summary>
/// <remarks>
/// 既定値は、AGV の種類を登録するときに、省略された値を埋めて残すのに使う。残す値はいつも具体的な数なので、
/// 残すときに「割り当てに戻す値は、充電に向かう値以上」を確かめられる。あとで既定値を変えても、登録済みの種類の値は変わらない。
/// </remarks>
public interface IDispatchingRegistry
{
    /// <summary>構成のデータ（AGV の種類も AGV も）が、まだ何もないか。</summary>
    Task<bool> IsEmptyAsync(CancellationToken cancellationToken);

    /// <summary>システム全体の充電の既定値を設定する（設定し直せる。登録済みの種類の値は変わらない）。</summary>
    /// <exception cref="ArgumentException">値が 0〜100% でないか、割り当てに戻す値が充電に向かう値より小さいとき（頼みの誤り）。</exception>
    Task SetChargingDefaultsAsync(int goChargeBelowPercent, int resumeAtPercent, CancellationToken cancellationToken);

    /// <summary>システム全体の充電の既定値（設定していなければ 20% と 80%）。種類を加えるときに省いた値を埋めるのに使う。</summary>
    Task<(int GoChargeBelowPercent, int ResumeAtPercent)> ChargingDefaultsAsync(CancellationToken cancellationToken);

    /// <summary>
    /// AGV の種類を登録する。充電の設定値は省略でき、省略したら、そのときの既定値（設定していなければ 20% と 80%）で埋めて残す。
    /// </summary>
    Task AddAgvTypeAsync(string id, ChargePercent goChargeBelowPercent, ChargePercent resumeAtPercent, CancellationToken cancellationToken);

    /// <summary>AGV の種類の充電の値を変える。</summary>
    /// <exception cref="ArgumentException">値が 0〜100% でないか、割り当てに戻す値が充電に向かう値より小さいとき（頼みの誤り）。</exception>
    Task<AgvTypeChangeResult> UpdateAgvTypeAsync(string id, int goChargeBelowPercent, int resumeAtPercent, CancellationToken cancellationToken);

    /// <summary>AGV の種類を消す。使う AGV があれば、断る。</summary>
    Task<AgvTypeChangeResult> DeleteAgvTypeAsync(string id, CancellationToken cancellationToken);

    /// <summary>AGV の種類（ID の順）。</summary>
    Task<IReadOnlyList<DispatchingAgvTypeSettings>> LoadAgvTypesAsync(CancellationToken cancellationToken);

    /// <summary>登録してある AGV と、使う種類とキャリアの種類（ID の順）。</summary>
    Task<IReadOnlyList<DispatchingAgvRegistration>> LoadAgvRegistrationsAsync(CancellationToken cancellationToken);

    /// <summary>AGV を登録する。種類は、先に登録しておく。</summary>
    /// <exception cref="InvalidOperationException">種類が登録されていないとき。</exception>
    Task AddAgvAsync(AgvSerialNumber id, string typeId, CarrierTypeId carrier, CancellationToken cancellationToken);

    /// <summary>AGV の種類とキャリアの種類を変える。</summary>
    /// <exception cref="InvalidOperationException">AGV か種類が登録されていないとき。</exception>
    Task UpdateAgvAsync(AgvSerialNumber id, string typeId, CarrierTypeId carrier, CancellationToken cancellationToken);

    /// <summary>AGV の登録を消す。登録されていなければ、何もしない。</summary>
    Task RemoveAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken);

    /// <summary>その種類を使う AGV（ID の順）。</summary>
    Task<IReadOnlyList<AgvSerialNumber>> AgvsOfTypeAsync(string typeId, CancellationToken cancellationToken);

    /// <summary>登録されている AGV を、種類の充電の設定値と一緒に読む（ID の順）。</summary>
    Task<IReadOnlyList<DispatchingAgvConfiguration>> LoadAgvsAsync(CancellationToken cancellationToken);
}

/// <summary>
/// AGV の種類を加えるときの、充電の値（そのときの既定値を使うか、決めた値か）。
/// </summary>
public abstract record ChargePercent
{
    /// <summary>そのときの既定値で埋める。</summary>
    public static ChargePercent Default { get; } = new DefaultChargePercent();

    /// <summary>決めた値（0〜100%）。</summary>
    public static ChargePercent Of(int percent) => new FixedChargePercent(percent);
}

/// <summary>そのときの既定値で埋める。</summary>
public sealed record DefaultChargePercent : ChargePercent;

/// <summary>決めた値（0〜100%）。</summary>
public sealed record FixedChargePercent : ChargePercent
{
    public FixedChargePercent(int Percent)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(Percent);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Percent, 100);
        this.Percent = Percent;
    }

    public int Percent { get; }
}
