using FlowHub.Equipment.Contracts;
using FlowHub.Works.Contracts;

namespace FlowHub.Works.Domain;

/// <summary>異常のワークの所在の手直しの決まり（副作用のない計算）。docs/domain.md「装置とのやり取り（ワーク）」。</summary>
internal static class WorkCorrections
{
    /// <summary>
    /// 直してよいか。よければ <see cref="LocationCorrectionResult.Corrected"/> と、その所在でのワークの形を返す。
    /// 直せるのは、異常のワーク（所在不明、AGV の中、装置の上で要確認）だけ。所在と終わった工程の数は、レシピと合うこと：
    /// 装置で加工中ならその装置が次の工程に、加工が終わったならその装置が最後に終えた工程にあり、ローダーならまだ工程がないか、すべて終わったこと。
    /// 形は、装置で加工中なら受け取る形、終わったなら出す形、ローダーなら入庫する形（工程がない）か出庫する形（すべて終わった）。
    /// </summary>
    public static (LocationCorrectionResult Result, WorkForm Form) Check(
        WorkRecord? work,
        WorkLocation location,
        int completedSteps,
        IReadOnlyDictionary<DeviceSerialNumber, DeviceWorkSetting> devices,
        IReadOnlyDictionary<LoaderSerialNumber, LoaderWorkSetting> loaders)
    {
        ArgumentNullException.ThrowIfNull(location);
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(loaders);
        if (work is null)
        {
            return (LocationCorrectionResult.WorkNotFound, default);
        }

        if (work.Location is not (WorkLocationUnknown or InAgv or OnDevice { Phase: DeviceWorkPhase.NeedsCheck }))
        {
            return (LocationCorrectionResult.NotAbnormal, default);
        }

        if (work.Stage is not WorkDesignated { Recipe.Steps: var steps })
        {
            return (LocationCorrectionResult.NotDesignated, default);
        }

        if (completedSteps < 0 || completedSteps > steps.Count)
        {
            return (LocationCorrectionResult.StepsOutOfRange, default);
        }

        bool InStep(int index, DeviceSerialNumber device) => index >= 0 && index < steps.Count && steps[index].Devices.Any(d => d.Device == device);

        return location switch
        {
            OnLoader { Loader: var loader } when !loaders.ContainsKey(loader) => (LocationCorrectionResult.PlaceNotConfigured, default),
            OnLoader { Loader: var loader } when completedSteps == 0 => (LocationCorrectionResult.Corrected, loaders[loader].Input),
            OnLoader { Loader: var loader } when completedSteps == steps.Count => (LocationCorrectionResult.Corrected, loaders[loader].Output),
            OnLoader => (LocationCorrectionResult.DoesNotFitRecipe, default),
            OnDevice { Device: var device } when !devices.ContainsKey(device) => (LocationCorrectionResult.PlaceNotConfigured, default),
            OnDevice { Device: var device, Phase: DeviceWorkPhase.Processing } when InStep(completedSteps, device) => (LocationCorrectionResult.Corrected, devices[device].Input),
            OnDevice { Device: var device, Phase: DeviceWorkPhase.Finished } when InStep(completedSteps - 1, device) => (LocationCorrectionResult.Corrected, devices[device].Output),
            OnDevice => (LocationCorrectionResult.DoesNotFitRecipe, default),
            _ => throw new ArgumentException($"直す所在として扱えません（{location}）。", nameof(location)),
        };
    }

    /// <summary>
    /// 異常のワークの所在と終わった工程の数を直す（<see cref="Check"/> で確かめる）。直したら、形を所在に合わせ、待ち始めた時刻を今にし、
    /// 予約を解く（知らせは、ほかのワークが使える。レシピの続きから運ぶ）。
    /// </summary>
    public static LedgerDecision<LocationCorrectionResult> Correct(
        WorkLedgerSnapshot current, WorkId work, WorkLocation location, int completedSteps, WorkSettingsView settings, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(settings);
        var (result, form) = Check(current.Find(work), location, completedSteps, settings.Devices, settings.Loaders);
        if (result != LocationCorrectionResult.Corrected)
        {
            return LedgerDecision.Unchanged(result, current);
        }

        var record = current.Works.Single(w => w.Id == work);
        var corrected = record with
        {
            Location = location,
            Form = form,
            Stage = ((WorkDesignated)record.Stage) with { CompletedSteps = completedSteps },
            WaitingSince = now,
        };
        return new LedgerDecision<LocationCorrectionResult>(result, current.Replace(corrected).ReleasingReservationOf(work).Sorted())
        {
            Writes = [new LedgerWrite.SaveWork(corrected)],
            Notices = [new LedgerNotice.WaitingChanged($"work:{work}")],
        };
    }
}
