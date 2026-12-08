using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Works.Domain;

/// <summary>入庫したワークへの指定の決まり（副作用のない計算）。docs/domain.md「ローダーと入出庫」。</summary>
internal static class WorkDesignations
{
    /// <summary>
    /// レシピの形が、ワークの形とローダーの出庫する形に合うか。合わなければ断るわけ、合えば <see cref="DesignationResult.Designated"/>。
    /// 最初の工程のどの装置も、ワークの形を受け取り、最後の工程のどの装置も、出庫する形で出すこと。
    /// </summary>
    public static DesignationResult FormsFit(WorkForm workForm, WorkForm exitForm, Recipe recipe, IReadOnlyDictionary<DeviceSerialNumber, DeviceWorkSetting> settings)
    {
        ArgumentNullException.ThrowIfNull(recipe);
        ArgumentNullException.ThrowIfNull(settings);
        if (recipe.Steps[0].Devices.Any(d => !settings.TryGetValue(d.Device, out var s) || s.Input != workForm))
        {
            return DesignationResult.InputFormMismatch;
        }

        return recipe.Steps[^1].Devices.Any(d => !settings.TryGetValue(d.Device, out var s) || s.Output != exitForm)
            ? DesignationResult.OutputFormMismatch
            : DesignationResult.Designated;
    }

    /// <summary>仮の ID（決まった頭に、6桁の通し番号）。</summary>
    public static WorkId TemporaryId(int number) => new($"TMP-{number.ToString("D6", System.Globalization.CultureInfo.InvariantCulture)}");
}
