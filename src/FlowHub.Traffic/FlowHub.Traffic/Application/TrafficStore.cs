using FlowHub.Routing.Contracts;
using FlowHub.Traffic.Contracts;

namespace FlowHub.Traffic.Application;

/// <summary>
/// 交通整理が残すものを置く先（ポート）。決まりごと（ID や名前の重なり、使っている種類は消さない、種類は先に登録する、
/// 新しい AGV は切り離しから始める）は <see cref="TrafficStore"/> が受け持ち、ここはそのとおりに読み書きするだけにする。
/// </summary>
internal interface ITrafficRepository : ICommandNumberStore, IControlStatusStore, IAgvTravelStore
{
    /// <summary>AGV の種類も AGV も、まだ何もないか。</summary>
    Task<bool> IsEmptyAsync(CancellationToken cancellationToken);

    /// <summary>AGV の種類（ID の順）。</summary>
    Task<IReadOnlyList<AgvTypeSettings>> LoadAgvTypesAsync(CancellationToken cancellationToken);

    /// <summary>AGV の種類を加える。</summary>
    Task AddAgvTypeAsync(AgvTypeSettings settings, CancellationToken cancellationToken);

    /// <summary>登録してある AGV の種類を書き換える。</summary>
    Task UpdateAgvTypeAsync(AgvTypeSettings settings, CancellationToken cancellationToken);

    /// <summary>AGV の種類を消す。</summary>
    Task DeleteAgvTypeAsync(string id, CancellationToken cancellationToken);

    /// <summary>登録してある AGV と、使う種類（ID の順）。</summary>
    Task<IReadOnlyList<TrafficAgvRegistration>> LoadAgvRegistrationsAsync(CancellationToken cancellationToken);

    /// <summary>AGV を加える。</summary>
    Task AddAgvAsync(TrafficAgvRegistration registration, ControlStatus status, CancellationToken cancellationToken);

    /// <summary>登録してある AGV の種類を書き換える。</summary>
    Task SetAgvTypeAsync(AgvSerialNumber id, string typeId, CancellationToken cancellationToken);

    /// <summary>AGV の登録と走行を消す。コマンドの番号は消さない（登録し直したら続きから数える）。登録されていなければ、何もしない。</summary>
    Task RemoveAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken);

    /// <summary>種類が決まっている AGV を、種類の動きの速さと一緒に読む（ID の順）。</summary>
    Task<IReadOnlyList<AgvConfiguration>> LoadAgvsAsync(CancellationToken cancellationToken);
}

/// <summary>
/// 交通整理が残すものの窓口。AGV の種類と AGV の登録の決まりごとを受け持ち、コマンドの番号とコントロールステータスは、そのまま残す先に頼む。
/// </summary>
internal sealed class TrafficStore(ITrafficRepository repository) : ITrafficStore
{
    public Task<bool> IsEmptyAsync(CancellationToken cancellationToken) => repository.IsEmptyAsync(cancellationToken);

    public Task AddAgvTypeAsync(string id, MotionProfile motion, CancellationToken cancellationToken) =>
        AddAgvTypeAsync(id, motion, canTravelSpecialTransfer: false, cancellationToken);

    public async Task AddAgvTypeAsync(string id, MotionProfile motion, bool canTravelSpecialTransfer, CancellationToken cancellationToken)
    {
        var result = await AddAgvTypeAsync(new AgvTypeSettings(id, id, motion, canTravelSpecialTransfer), cancellationToken).ConfigureAwait(false);
        if (result != AgvTypeSaveResult.Saved)
        {
            throw new InvalidOperationException($"AGV の種類 {id} を登録できません（{result}）。");
        }
    }

    public async Task<AgvTypeSaveResult> AddAgvTypeAsync(AgvTypeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Id);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Name);
        ArgumentNullException.ThrowIfNull(settings.Motion);

        var types = await repository.LoadAgvTypesAsync(cancellationToken).ConfigureAwait(false);
        if (types.Any(t => t.Id == settings.Id))
        {
            return AgvTypeSaveResult.IdTaken;
        }

        if (types.Any(t => t.Name == settings.Name))
        {
            return AgvTypeSaveResult.NameTaken;
        }

        await repository.AddAgvTypeAsync(settings, cancellationToken).ConfigureAwait(false);
        return AgvTypeSaveResult.Saved;
    }

    public async Task<AgvTypeSaveResult> UpdateAgvTypeAsync(AgvTypeSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentException.ThrowIfNullOrWhiteSpace(settings.Name);
        ArgumentNullException.ThrowIfNull(settings.Motion);

        var types = await repository.LoadAgvTypesAsync(cancellationToken).ConfigureAwait(false);
        if (!types.Any(t => t.Id == settings.Id))
        {
            return AgvTypeSaveResult.NotFound;
        }

        if (types.Any(t => t.Name == settings.Name && t.Id != settings.Id))
        {
            return AgvTypeSaveResult.NameTaken;
        }

        await repository.UpdateAgvTypeAsync(settings, cancellationToken).ConfigureAwait(false);
        return AgvTypeSaveResult.Saved;
    }

    public async Task<AgvTypeDeleteResult> DeleteAgvTypeAsync(string id, CancellationToken cancellationToken)
    {
        if (!await AgvTypeExistsAsync(id, cancellationToken).ConfigureAwait(false))
        {
            return AgvTypeDeleteResult.NotFound;
        }

        if ((await AgvsOfTypeAsync(id, cancellationToken).ConfigureAwait(false)).Count > 0)
        {
            return AgvTypeDeleteResult.InUse;
        }

        await repository.DeleteAgvTypeAsync(id, cancellationToken).ConfigureAwait(false);
        return AgvTypeDeleteResult.Deleted;
    }

    public Task<IReadOnlyList<AgvTypeSettings>> LoadAgvTypesAsync(CancellationToken cancellationToken) =>
        repository.LoadAgvTypesAsync(cancellationToken);

    public Task<IReadOnlyList<TrafficAgvRegistration>> LoadAgvRegistrationsAsync(CancellationToken cancellationToken) =>
        repository.LoadAgvRegistrationsAsync(cancellationToken);

    public async Task<IReadOnlyList<AgvSerialNumber>> AgvsOfTypeAsync(string typeId, CancellationToken cancellationToken) =>
        [.. (await repository.LoadAgvRegistrationsAsync(cancellationToken).ConfigureAwait(false)).Where(r => r.Type is AgvTypeChosen chosen && chosen.TypeId == typeId).Select(r => r.Id)];

    public async Task AddAgvAsync(AgvSerialNumber id, string typeId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(typeId);
        await EnsureAgvTypeAsync(typeId, cancellationToken).ConfigureAwait(false);
        await repository.AddAgvAsync(new TrafficAgvRegistration(id, AgvTypeChoice.Of(typeId)), ControlStatus.Detached, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>種類を決めないまま、切り離しの AGV として登録する（未登録の AGV が初めて GET してきたとき）。もう登録してあれば、何もしない。</summary>
    public async Task AddUnconfiguredAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken)
    {
        if (await AgvExistsAsync(id, cancellationToken).ConfigureAwait(false))
        {
            return;
        }

        await repository.AddAgvAsync(new TrafficAgvRegistration(id, AgvTypeChoice.Undecided), ControlStatus.Detached, cancellationToken).ConfigureAwait(false);
    }

    public async Task SetAgvTypeAsync(AgvSerialNumber id, string typeId, CancellationToken cancellationToken)
    {
        await EnsureAgvTypeAsync(typeId, cancellationToken).ConfigureAwait(false);
        if (!await AgvExistsAsync(id, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"{id} は DB に登録されていません。");
        }

        await repository.SetAgvTypeAsync(id, typeId, cancellationToken).ConfigureAwait(false);
    }

    public Task RemoveAgvAsync(AgvSerialNumber id, CancellationToken cancellationToken) => repository.RemoveAgvAsync(id, cancellationToken);

    public Task<IReadOnlyList<AgvConfiguration>> LoadAgvsAsync(CancellationToken cancellationToken) => repository.LoadAgvsAsync(cancellationToken);

    // ---- コントロールステータスとコマンドの番号（そのまま残す先に頼む） ----

    public ControlStatus StatusOf(AgvSerialNumber id) => repository.StatusOf(id);

    public void Save(AgvSerialNumber id, ControlStatus status) => repository.Save(id, status);

    public long NextNumberOf(AgvSerialNumber id) => repository.NextNumberOf(id);

    public void Save(AgvSerialNumber id, long nextNumber) => repository.Save(id, nextNumber);

    public IReadOnlyDictionary<AgvSerialNumber, string> LoadTravels() => repository.LoadTravels();

    public void SaveTravels(IReadOnlyDictionary<AgvSerialNumber, string> travels) => repository.SaveTravels(travels);

    private async Task<bool> AgvTypeExistsAsync(string typeId, CancellationToken cancellationToken) =>
        (await repository.LoadAgvTypesAsync(cancellationToken).ConfigureAwait(false)).Any(t => t.Id == typeId);

    private async Task<bool> AgvExistsAsync(AgvSerialNumber id, CancellationToken cancellationToken) =>
        (await repository.LoadAgvRegistrationsAsync(cancellationToken).ConfigureAwait(false)).Any(r => r.Id == id);

    private async Task EnsureAgvTypeAsync(string typeId, CancellationToken cancellationToken)
    {
        if (!await AgvTypeExistsAsync(typeId, cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException($"AGV の種類 {typeId} は登録されていません。");
        }
    }
}
