namespace FlowHub.Dispatching.Domain;

/// <summary>
/// 充電の設定。値は AGV の種類や構成ごとに変えられる。
/// </summary>
internal sealed record ChargingPolicy
{
    /// <param name="GoChargeBelowPercent">充電残量がこの値を下回ったら、搬送を割り当てず充電に向かわせる（0〜100）。</param>
    /// <param name="ResumeAtPercent">充電に向かった AGV は、この値以上に回復したら割り当てに戻す（0〜100）。充電に向かう値以上（同じ値はよい）。</param>
    public ChargingPolicy(int GoChargeBelowPercent, int ResumeAtPercent)
    {
        ThrowIfNotPercent(GoChargeBelowPercent, nameof(GoChargeBelowPercent));
        ThrowIfNotPercent(ResumeAtPercent, nameof(ResumeAtPercent));
        ArgumentOutOfRangeException.ThrowIfLessThan(ResumeAtPercent, GoChargeBelowPercent, nameof(ResumeAtPercent));
        this.GoChargeBelowPercent = GoChargeBelowPercent;
        this.ResumeAtPercent = ResumeAtPercent;
    }

    public int GoChargeBelowPercent { get; }

    public int ResumeAtPercent { get; }

    /// <summary>
    /// 充電残量の点で、搬送を割り当てられるか。
    /// </summary>
    /// <param name="batteryPercent">今の充電残量。</param>
    /// <param name="recoveringCharge">充電に向かったあと、まだ割り当てに戻していないか。</param>
    public bool AllowsAssignment(int batteryPercent, bool recoveringCharge) =>
        recoveringCharge ? batteryPercent >= ResumeAtPercent : batteryPercent >= GoChargeBelowPercent;

    private static void ThrowIfNotPercent(int value, string paramName)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(value, paramName);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, 100, paramName);
    }
}
