using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Dispatching.Contracts;

namespace FlowHub.Dispatching.Application;

/// <summary>
/// 配車の登録を残す先（ポート）。決まりごと（充電の設定値の確かめ、既定値で埋める、使っている種類は消さない）は
/// <see cref="DispatchingRegistry"/> が受け持ち、ここはそのとおりに読み書きするだけにする。
/// </summary>
internal interface IDispatchingRegistryRepository
{
    /// <summary>AGV の種類も AGV も、まだ何もないか。</summary>
    Task<bool> IsEmptyAsync(CancellationToken cancellationToken);

    /// <summary>システム全体の充電の既定値。設定していなければ null。</summary>
    Task<(int GoChargeBelowPercent, int ResumeAtPercent)?> FindChargingDefaultsAsync(CancellationToken cancellationToken);

    /// <summary>システム全体の充電の既定値を書く。</summary>
    Task SaveChargingDefaultsAsync(int goChargeBelowPercent, int resumeAtPercent, CancellationToken cancellationToken);

    /// <summary>AGV の種類。登録されていなければ null。</summary>
    Task<DispatchingAgvTypeSettings?> FindAgvTypeAsync(string id, CancellationToken cancellationToken);

    /// <summary>AGV の種類を加える。</summary>
    Task AddAgvTypeAsync(DispatchingAgvTypeSettings settings, CancellationToken cancellationToken);

    /// <summary>登録してある AGV の種類を書き換える。</summary>
    Task UpdateAgvTypeAsync(DispatchingAgvTypeSettings settings, CancellationToken cancellationToken);

    /// <summary>AGV の種類を消す。</summary>
    Task DeleteAgvTypeAsync(string id, CancellationToken cancellationToken);

    /// <summary>AGV の種類（ID の順）。</summary>
    Task<IReadOnlyList<DispatchingAgvTypeSettings>> LoadAgvTypesAsync(CancellationToken cancellationToken);

    /// <summary>登録してある AGV（ID の順）。</summary>
    Task<IReadOnlyList<DispatchingAgvRegistration>> LoadAgvRegistrationsAsync(CancellationToken cancellationToken);

    /// <summary>AGV の登録。登録されていなければ null。</summary>
    Task<DispatchingAgvRegistration?> FindAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken);

    /// <summary>AGV を加える。</summary>
    Task AddAgvAsync(DispatchingAgvRegistration registration, CancellationToken cancellationToken);

    /// <summary>登録してある AGV を書き換える。</summary>
    Task UpdateAgvAsync(DispatchingAgvRegistration registration, CancellationToken cancellationToken);

    /// <summary>AGV の登録を消す。登録されていなければ、何もしない。</summary>
    Task RemoveAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken);

    /// <summary>登録されている AGV を、種類の充電の設定値と一緒に読む（ID の順）。</summary>
    Task<IReadOnlyList<DispatchingAgvConfiguration>> LoadAgvsAsync(CancellationToken cancellationToken);
}

/// <summary>
/// 配車の登録。充電の設定値を確かめ、省いた値を既定値で埋め、使っている種類は消さない。
/// 次に付ける搬送の番号は、渡された保存場所へそのまま読み書きする。
/// </summary>
internal sealed class DispatchingRegistry(IDispatchingRegistryRepository repository, ITransportNumberStore transportNumbers) : IDispatchingStore
{
    public long NextTransportNumber() => transportNumbers.NextTransportNumber();

    public void SaveNextTransportNumber(long nextNumber) => transportNumbers.SaveNextTransportNumber(nextNumber);

    public Task<bool> IsEmptyAsync(CancellationToken cancellationToken) => repository.IsEmptyAsync(cancellationToken);

    public Task SetChargingDefaultsAsync(int goChargeBelowPercent, int resumeAtPercent, CancellationToken cancellationToken)
    {
        EnsureValid(goChargeBelowPercent, resumeAtPercent);
        return repository.SaveChargingDefaultsAsync(goChargeBelowPercent, resumeAtPercent, cancellationToken);
    }

    public async Task<(int GoChargeBelowPercent, int ResumeAtPercent)> ChargingDefaultsAsync(CancellationToken cancellationToken) =>
        await repository.FindChargingDefaultsAsync(cancellationToken).ConfigureAwait(false)
            ?? (ChargingDefaults.InitialGoChargeBelowPercent, ChargingDefaults.InitialResumeAtPercent);

    public async Task AddAgvTypeAsync(string id, ChargePercent goChargeBelowPercent, ChargePercent resumeAtPercent, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(goChargeBelowPercent);
        ArgumentNullException.ThrowIfNull(resumeAtPercent);

        var defaults = await ChargingDefaultsAsync(cancellationToken).ConfigureAwait(false);
        var filledGoBelow = Filled(goChargeBelowPercent, defaults.GoChargeBelowPercent);
        var filledResumeAt = Filled(resumeAtPercent, defaults.ResumeAtPercent);
        EnsureValid(filledGoBelow, filledResumeAt);

        await repository.AddAgvTypeAsync(new DispatchingAgvTypeSettings(id, filledGoBelow, filledResumeAt), cancellationToken).ConfigureAwait(false);
    }

    public async Task<AgvTypeChangeResult> UpdateAgvTypeAsync(string id, int goChargeBelowPercent, int resumeAtPercent, CancellationToken cancellationToken)
    {
        EnsureValid(goChargeBelowPercent, resumeAtPercent);
        if (await repository.FindAgvTypeAsync(id, cancellationToken).ConfigureAwait(false) is null)
        {
            return AgvTypeChangeResult.NotFound;
        }

        await repository.UpdateAgvTypeAsync(new DispatchingAgvTypeSettings(id, goChargeBelowPercent, resumeAtPercent), cancellationToken).ConfigureAwait(false);
        return AgvTypeChangeResult.Changed;
    }

    public async Task<AgvTypeChangeResult> DeleteAgvTypeAsync(string id, CancellationToken cancellationToken)
    {
        if (await repository.FindAgvTypeAsync(id, cancellationToken).ConfigureAwait(false) is null)
        {
            return AgvTypeChangeResult.NotFound;
        }

        if ((await AgvsOfTypeAsync(id, cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            return AgvTypeChangeResult.InUse;
        }

        await repository.DeleteAgvTypeAsync(id, cancellationToken).ConfigureAwait(false);
        return AgvTypeChangeResult.Changed;
    }

    public Task<IReadOnlyList<DispatchingAgvTypeSettings>> LoadAgvTypesAsync(CancellationToken cancellationToken) =>
        repository.LoadAgvTypesAsync(cancellationToken);

    public Task<IReadOnlyList<DispatchingAgvRegistration>> LoadAgvRegistrationsAsync(CancellationToken cancellationToken) =>
        repository.LoadAgvRegistrationsAsync(cancellationToken);

    public async Task AddAgvAsync(AgvSerialNumber id, string typeId, CarrierTypeId carrier, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeId);
        await EnsureAgvTypeAsync(typeId, cancellationToken).ConfigureAwait(false);
        await repository.AddAgvAsync(new DispatchingAgvRegistration(id, typeId, carrier), cancellationToken).ConfigureAwait(false);
    }

    public async Task UpdateAgvAsync(AgvSerialNumber id, string typeId, CarrierTypeId carrier, CancellationToken cancellationToken)
    {
        await EnsureAgvTypeAsync(typeId, cancellationToken).ConfigureAwait(false);
        if (await repository.FindAgvAsync(id, cancellationToken).ConfigureAwait(false) is null)
        {
            throw new InvalidOperationException($"{id} は配車の DB に登録されていません。");
        }

        await repository.UpdateAgvAsync(new DispatchingAgvRegistration(id, typeId, carrier), cancellationToken).ConfigureAwait(false);
    }

    public Task RemoveAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken) => repository.RemoveAgvAsync(id, cancellationToken);

    public async Task<IReadOnlyList<AgvSerialNumber>> AgvsOfTypeAsync(string typeId, CancellationToken cancellationToken) =>
        [.. (await repository.LoadAgvRegistrationsAsync(cancellationToken).ConfigureAwait(false)).Where(r => r.TypeId == typeId).Select(r => r.Id)];

    public Task<IReadOnlyList<DispatchingAgvConfiguration>> LoadAgvsAsync(CancellationToken cancellationToken) =>
        repository.LoadAgvsAsync(cancellationToken);

    private async Task EnsureAgvTypeAsync(string typeId, CancellationToken cancellationToken)
    {
        if (await repository.FindAgvTypeAsync(typeId, cancellationToken).ConfigureAwait(false) is null)
        {
            throw new InvalidOperationException($"AGV の種類 {typeId} は登録されていません。");
        }
    }

    /// <summary>
    /// 充電の設定値の決まり：どちらも 0〜100%、割り当てに戻す値は充電に向かう値以上（同じ値はよい）。
    /// </summary>
    private static void EnsureValid(int goChargeBelowPercent, int resumeAtPercent)
    {
        EnsurePercent(goChargeBelowPercent, nameof(goChargeBelowPercent));
        EnsurePercent(resumeAtPercent, nameof(resumeAtPercent));
        if (resumeAtPercent < goChargeBelowPercent)
        {
            throw new ArgumentException(
                $"割り当てに戻す値（{resumeAtPercent}%）が、充電に向かう値（{goChargeBelowPercent}%）より小さくなっています。",
                nameof(resumeAtPercent));
        }
    }

    private static void EnsurePercent(int percent, string name)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(percent, name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(percent, 100, name);
    }

    /// <summary>既定値を使うなら、その既定値で埋める。</summary>
    private static int Filled(ChargePercent percent, int defaultPercent) => percent switch
    {
        FixedChargePercent value => value.Percent,
        DefaultChargePercent => defaultPercent,
        _ => throw new ArgumentOutOfRangeException(nameof(percent), percent, "知らない充電の値です。"),
    };
}
