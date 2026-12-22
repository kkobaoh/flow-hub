using FlowHub.BuildingBlocks;
using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Consumables.Domain;
using FlowHub.Dispatching.Contracts;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 消耗品の構成のうち、装置とステーションを、動いている間に加える・変える・消す（消耗品の構成の画面から）。
/// 名前（ID）は変えられない。受け渡しパネルは、公開中のマップの受け渡しパネルで、ほかの装置とステーションが使っていないものだけ。
/// </summary>
/// <remarks>
/// 公開中のマップの受け渡しパネル（特殊消耗品受け渡しパネルを含む）は、呼ぶ側（組み立て）がマップから読んで渡す。
/// 受け渡しパネルは、変えるときだけ確かめる（変えなければ、マップが変わっていても、ストッカーだけを変えられる）。
/// 受け渡す相手の登録（Equipment）には、ロックの中で先に書く（ロックを取る順番は、消耗品の管理 → Equipment）。
/// </remarks>
internal sealed class EquipmentEditor(ConsumablesState state, ConfigurationEditor configuration, IDeviceRegistry? deviceRegistry, IStationRegistry? stationRegistry)
{
    /// <summary>
    /// 装置を加える。ストッカーの設定はまだないので、不足も回収もない装置として判断の対象になる。
    /// 装置の種類は、シリアルナンバーの先頭の2文字にする（形が違って読めなければ、加えられない）。
    /// </summary>
    public Task<ConfigurationChangeResult> AddDeviceAsync(DeviceLayout layout, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken) =>
        AddDeviceAsync(layout, new KindNotGiven(), transferPanels, cancellationToken);

    /// <summary>装置を加える。装置の種類は、渡したものにする。</summary>
    public Task<ConfigurationChangeResult> AddDeviceAsync(DeviceLayout layout, DeviceKind kind, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return AddDeviceAsync(layout, new KindGiven(kind), transferPanels, cancellationToken);
    }

    /// <summary>
    /// ストッカーもプレートの置き場所もない装置も、加えられる（ワークだけを扱う装置。消耗品の搬送の対象にならない）。
    /// 装置の登録（Equipment）につないでいれば、ロックの中で、先に登録へ書く（ロックを取る順番は、消耗品の管理 → Equipment）。
    /// 消耗品の設定を保存できなかったら、登録を取り消してから、失敗を伝える。
    /// </summary>
    private Task<ConfigurationChangeResult> AddDeviceAsync(DeviceLayout layout, KindInput kind, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(transferPanels);
        return configuration.ChangeConfigurationAsync(CorrelationIds.Of("device", layout.Id), async () =>
        {
            if (state.Catalog.Devices.ContainsKey(layout.Id))
            {
                return ConfigurationChangeResult.AlreadyRegistered;
            }

            if (!state.IsPanelAvailable(layout.TransferPanel, transferPanels))
            {
                return ConfigurationChangeResult.PanelUnavailable;
            }

            if (deviceRegistry is not null)
            {
                if (DeviceKinds.Resolve(kind, layout.Id) is not KindGiven { Kind: var resolved })
                {
                    return ConfigurationChangeResult.KindRequired;
                }

                var registered = await deviceRegistry.AddAsync(new DeviceRegistration(layout.Id, layout.TransferPanel, resolved), transferPanels, cancellationToken).ConfigureAwait(false);
                if (RegistrationResults.Refusal(registered) is { } refusal)
                {
                    return refusal;
                }
            }

            try
            {
                state.Save(p => p.SaveDevice(layout));
                state.SaveNow(); // その場で残す（残せなければ、登録を取り消す。2026-12-21）
            }
            catch (Exception saveFailure) when (deviceRegistry is not null)
            {
                // 消耗品の設定が書けなかった：登録を取り消す。取り消せなければ、登録だけが残る（戻さない。知らせて、人が設定し直すか消す）
                var undoFailure = await TryWriteRegistrationAsync(() => deviceRegistry.RemoveAsync(layout.Id, CancellationToken.None)).ConfigureAwait(false);
                if (undoFailure is null)
                {
                    throw;
                }

                return new DeviceRegistrationLeft(layout.Id, RegistrationDivergence.AddedWithoutSettings, new AggregateException(saveFailure, undoFailure), ConsumablesChanged: false);
            }

            state.Catalog.PutDevice(layout);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>
    /// 装置の受け渡しパネルと、ストッカーごとのスロットの数を変える。受け渡しパネルは、使われていないときだけ変えられる。
    /// 減らすストッカーとスロットは空のときだけで、減らしたあとのスロットの数がストッカーの設定の個数の合計を下回るなら断る。
    /// 装置の種類は、変えない。
    /// </summary>
    public Task<ConfigurationChangeResult> UpdateDeviceAsync(DeviceLayout layout, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken) =>
        UpdateDeviceAsync(layout, new KindNotGiven(), transferPanels, cancellationToken);

    /// <summary>装置を変える。装置の種類も、渡したものに変える。</summary>
    public Task<ConfigurationChangeResult> UpdateDeviceAsync(DeviceLayout layout, DeviceKind kind, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(kind);
        return UpdateDeviceAsync(layout, new KindGiven(kind), transferPanels, cancellationToken);
    }

    private Task<ConfigurationChangeResult> UpdateDeviceAsync(DeviceLayout layout, KindInput kind, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(transferPanels);
        return configuration.ChangeConfigurationAsync(CorrelationIds.Of("device", layout.Id), async () =>
        {
            if (!state.Catalog.Devices.TryGetValue(layout.Id, out var before))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (before.TransferPanel != layout.TransferPanel)
            {
                if (state.IsDeviceInUse(layout.Id))
                {
                    return ConfigurationChangeResult.InUse;
                }

                if (!state.IsPanelAvailable(layout.TransferPanel, transferPanels))
                {
                    return ConfigurationChangeResult.PanelUnavailable;
                }
            }

            var kept = layout.AllSlots.ToHashSet();
            if (state.OccupiedSlots(layout.Id).Any(slot => !kept.Contains(slot)))
            {
                return ConfigurationChangeResult.SlotsOccupied;
            }

            if (Enumerable.Range(layout.PlatePlaces + 1, Math.Max(0, before.PlatePlaces - layout.PlatePlaces)).Any(place => state.IsPlaceOccupied(layout.Id, place)))
            {
                return ConfigurationChangeResult.PlacesOccupied;
            }

            if (state.Catalog.Settings.TryGetValue(layout.Id, out var setting) && setting.Counts.Values.Sum() > layout.SlotsPerStocker.Sum())
            {
                return ConfigurationChangeResult.ExceedsStockerSetting;
            }

            // 装置の登録（Equipment）へ、先に書く。消耗品の設定を保存できなかったら、登録をもとに戻す
            DeviceRegistration? registeredBefore = null;
            if (deviceRegistry is not null)
            {
                if (deviceRegistry.Find(layout.Id) is not RegisteredDevice { Registration: var current })
                {
                    throw new InvalidOperationException($"装置 {layout.Id} が、装置の登録（Equipment）にありません。");
                }

                var next = new DeviceRegistration(layout.Id, layout.TransferPanel, kind is KindGiven { Kind: var given } ? given : current.Kind);
                var registered = await deviceRegistry.UpdateAsync(next, transferPanels, cancellationToken).ConfigureAwait(false);
                if (RegistrationResults.Refusal(registered) is { } refusal)
                {
                    return refusal;
                }

                registeredBefore = current;
            }

            try
            {
                state.Save(p => p.SaveDevice(layout));
                state.SaveNow(); // その場で残す（残せなければ、登録を取り消す。2026-12-21）
            }
            catch (Exception saveFailure) when (deviceRegistry is not null && registeredBefore is not null)
            {
                // 登録をもとに戻す。戻せなければ、登録だけが変わったまま残る（知らせて、人が設定し直す）
                var undoFailure = await TryWriteRegistrationAsync(
                    () => deviceRegistry.UpdateAsync(registeredBefore, new HashSet<PanelId> { registeredBefore.TransferPanel }, CancellationToken.None)).ConfigureAwait(false);
                if (undoFailure is null)
                {
                    throw;
                }

                return new DeviceRegistrationLeft(layout.Id, RegistrationDivergence.ChangedWithoutSettings, new AggregateException(saveFailure, undoFailure), ConsumablesChanged: false);
            }

            state.Catalog.PutDevice(layout);
            if (setting is not null && setting.Places.Keys.Any(place => !layout.HasPlace(place)))
            {
                // 減った置き場所の設定も消す
                var trimmed = setting.WithPlacesUpTo(layout.PlatePlaces);
                state.Save(p => p.SaveStockerSetting(layout.Id, trimmed.Counts, trimmed.Priorities, trimmed.Places));
                state.Catalog.PutSetting(layout.Id, trimmed);
            }

            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>
    /// 装置を消す（使われていないときだけ）。ストッカーの設定と段取り替えのエラーも一緒に消す。
    /// 消耗品の設定を先に消し、そのあと装置の登録（Equipment）から消す（登録から消せなければ、消耗品の設定のない装置として登録に残り、失敗が呼び出した側へ伝わる）。
    /// </summary>
    public Task<ConfigurationChangeResult> DeleteDeviceAsync(DeviceSerialNumber device, CancellationToken cancellationToken) =>
        configuration.ChangeConfigurationAsync(CorrelationIds.Of("device", device), async () =>
        {
            if (!state.Catalog.Devices.ContainsKey(device))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (state.IsDeviceInUse(device))
            {
                return ConfigurationChangeResult.InUse;
            }

            // ほかのコンテキスト（ワークの管理など）が使っている装置は、消さない（消耗品の設定も消さない）
            if (deviceRegistry?.Find(device) is RegisteredDevice { Holders.Count: > 0 })
            {
                return ConfigurationChangeResult.InUse;
            }

            state.ClearSetupErrors(device); // 段取り替えのエラーも、DB から消してから忘れる
            state.Save(p => p.DeleteDevice(device));
            state.SaveNow(); // 消耗品の設定を消せてから、登録から消す（2026-12-21）
            state.Catalog.RemoveDevice(device);
            state.Catalog.RemoveSetting(device);
            if (deviceRegistry is not null
                && await TryWriteRegistrationAsync(() => deviceRegistry.RemoveAsync(device, cancellationToken)).ConfigureAwait(false) is { } removeFailure)
            {
                // 消耗品の設定は消えたが、登録から消せなかった（消耗品の設定のない装置として登録に残る。知らせて、人が消し直す）
                return new DeviceRegistrationLeft(device, RegistrationDivergence.RemovedSettingsOnly, removeFailure, ConsumablesChanged: true);
            }

            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>
    /// 装置の登録へ書く（取り消し、消すなど、消耗品の設定と揃えるための書き込み）。失敗したら、その例外を返す（成功なら null）。
    /// 書けたかどうかは、ずれとして呼んだ側が知らせる。
    /// </summary>
    private static async Task<Exception?> TryWriteRegistrationAsync(Func<Task<RegistrationResult>> write)
    {
        try
        {
            await write().ConfigureAwait(false);
            return null;
        }
        catch (Exception failure) when (failure is not OutOfMemoryException)
        {
            return failure;
        }
    }

    /// <summary>
    /// ステーションを加える（何台でも）。ステーションの登録（Equipment）につないでいれば、装置と同じく、ロックの中で先に登録へ書き、
    /// 消耗品の設定を保存できなかったら登録を取り消す（取り消せなければ、ずれを知らせる）。
    /// </summary>
    public Task<ConfigurationChangeResult> AddStationAsync(StationLayout layout, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(transferPanels);
        return configuration.ChangeConfigurationAsync(CorrelationIds.Of("station", layout.Id), async () =>
        {
            if (state.Catalog.Stations.ContainsKey(layout.Id))
            {
                return ConfigurationChangeResult.AlreadyRegistered;
            }

            if (!state.IsPanelAvailable(layout.TransferPanel, transferPanels))
            {
                return ConfigurationChangeResult.PanelUnavailable;
            }

            if (stationRegistry is not null
                && RegistrationResults.Refusal(await stationRegistry.AddAsync(new StationRegistration(layout.Id, layout.TransferPanel), transferPanels, cancellationToken).ConfigureAwait(false)) is { } refusal)
            {
                return refusal;
            }

            try
            {
                state.Save(p => p.SaveStation(layout));
                state.SaveNow(); // その場で残す（残せなければ、登録を取り消す。2026-12-21）
            }
            catch (Exception saveFailure) when (stationRegistry is not null)
            {
                var undoFailure = await TryWriteRegistrationAsync(() => stationRegistry.RemoveAsync(layout.Id, CancellationToken.None)).ConfigureAwait(false);
                if (undoFailure is null)
                {
                    throw;
                }

                return new StationRegistrationLeft(layout.Id, RegistrationDivergence.AddedWithoutSettings, new AggregateException(saveFailure, undoFailure), ConsumablesChanged: false);
            }

            state.Catalog.PutStation(layout);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>
    /// ステーションの受け渡しパネルと扱う消耗品の種類を変える（受け渡しパネルは、使われていないときだけ）。
    /// 受け渡しパネルを変えるときは、先にステーションの登録（Equipment）を変え、消耗品の設定を保存できなかったら、もとに戻す。
    /// </summary>
    public Task<ConfigurationChangeResult> UpdateStationAsync(StationLayout layout, IReadOnlySet<PanelId> transferPanels, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(layout);
        ArgumentNullException.ThrowIfNull(transferPanels);
        return configuration.ChangeConfigurationAsync(CorrelationIds.Of("station", layout.Id), async () =>
        {
            if (!state.Catalog.Stations.TryGetValue(layout.Id, out var before))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (before == layout)
            {
                return ConfigurationChangeResult.Saved;
            }

            if (before.Kinds.Except(layout.Kinds).Any(kind => state.IsKindInUseAt(layout.Id, kind)))
            {
                return ConfigurationChangeResult.InUse;
            }

            if (before.TransferPanel != layout.TransferPanel)
            {
                if (state.IsStationInUse(layout.Id))
                {
                    return ConfigurationChangeResult.InUse;
                }

                if (!state.IsPanelAvailable(layout.TransferPanel, transferPanels))
                {
                    return ConfigurationChangeResult.PanelUnavailable;
                }
            }

            var registry = before.TransferPanel != layout.TransferPanel ? stationRegistry : null;
            if (registry is not null
                && RegistrationResults.Refusal(await registry.UpdateAsync(new StationRegistration(layout.Id, layout.TransferPanel), transferPanels, cancellationToken).ConfigureAwait(false)) is { } refusal)
            {
                return refusal;
            }

            try
            {
                state.Save(p => p.SaveStation(layout));
                state.SaveNow(); // その場で残す（残せなければ、登録を取り消す。2026-12-21）
            }
            catch (Exception saveFailure) when (registry is not null)
            {
                var undoFailure = await TryWriteRegistrationAsync(
                    () => registry.UpdateAsync(new StationRegistration(before.Id, before.TransferPanel), new HashSet<PanelId> { before.TransferPanel }, CancellationToken.None)).ConfigureAwait(false);
                if (undoFailure is null)
                {
                    throw;
                }

                return new StationRegistrationLeft(layout.Id, RegistrationDivergence.ChangedWithoutSettings, new AggregateException(saveFailure, undoFailure), ConsumablesChanged: false);
            }

            state.Catalog.PutStation(layout);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>
    /// ステーションを消す（使われていないときだけ）。消耗品の設定を先に消し、そのあとステーションの登録（Equipment）から消す
    /// （登録から消せなければ、消耗品の設定のないステーションとして登録に残り、ずれを知らせる）。
    /// </summary>
    public Task<ConfigurationChangeResult> DeleteStationAsync(StationSerialNumber station, CancellationToken cancellationToken) =>
        configuration.ChangeConfigurationAsync(CorrelationIds.Of("station", station), async () =>
        {
            if (!state.Catalog.Stations.ContainsKey(station))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (state.IsStationInUse(station))
            {
                return ConfigurationChangeResult.InUse;
            }

            state.Save(p => p.DeleteStation(station));
            state.SaveNow(); // 消耗品の設定を消せてから、登録から消す（2026-12-21）
            state.StationPlates.ForgetStation(station);
            state.Catalog.RemoveStation(station);
            if (stationRegistry is not null
                && await TryWriteRegistrationAsync(() => stationRegistry.RemoveAsync(station, cancellationToken)).ConfigureAwait(false) is { } removeFailure)
            {
                return new StationRegistrationLeft(station, RegistrationDivergence.RemovedSettingsOnly, removeFailure, ConsumablesChanged: true);
            }

            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
}
