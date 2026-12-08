using FlowHub.Consumables.Domain;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Consumables.Contracts;
using FlowHub.Equipment.Contracts;

namespace FlowHub.Consumables.Application;

/// <summary>
/// 消耗品の構成のうち、装置とステーションを、動いている間に加える・変える・消す（消耗品の構成の画面から）。
/// 名前（ID）は変えられない。受け渡しパネルは、公開中のマップの受け渡しパネルで、ほかの装置とステーションが使っていないものだけ。
/// </summary>
/// <remarks>
/// 公開中のマップの受け渡しパネル（特殊消耗品受け渡しパネルを含む）は、呼ぶ側（組み立て）がマップから読んで渡す。
/// 受け渡しパネルは、変えるときだけ確かめる（変えなければ、マップが変わっていても、ストッカーだけを変えられる）。
/// </remarks>
public sealed partial class ConsumablesService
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
        return ChangeConfigurationAsync($"device:{layout.Id}", async () =>
        {
            if (_catalog.Devices.ContainsKey(layout.Id))
            {
                return ConfigurationChangeResult.AlreadyRegistered;
            }

            if (!IsPanelAvailable(layout.TransferPanel, transferPanels))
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
                if (DeviceRegistrations.Refusal(registered) is { } refusal)
                {
                    return refusal;
                }
            }

            try
            {
                _persistence.SaveDevice(layout);
            }
            catch (Exception saveFailure) when (deviceRegistry is not null)
            {
                // 消耗品の設定が書けなかった：登録を取り消す。取り消せなければ、登録だけが残る（戻さない。知らせて、人が設定し直すか消す）
                var undoFailure = await UndoRegistrationAsync(() => deviceRegistry.RemoveAsync(layout.Id, CancellationToken.None)).ConfigureAwait(false);
                if (undoFailure is null)
                {
                    throw;
                }

                return new DeviceRegistrationLeft(layout.Id, RegistrationDivergence.AddedWithoutSettings, new AggregateException(saveFailure, undoFailure), ConsumablesChanged: false);
            }

            _catalog.PutDevice(layout);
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
        return ChangeConfigurationAsync($"device:{layout.Id}", async () =>
        {
            if (!_catalog.Devices.TryGetValue(layout.Id, out var before))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (before.TransferPanel != layout.TransferPanel)
            {
                if (IsDeviceInUse(layout.Id))
                {
                    return ConfigurationChangeResult.InUse;
                }

                if (!IsPanelAvailable(layout.TransferPanel, transferPanels))
                {
                    return ConfigurationChangeResult.PanelUnavailable;
                }
            }

            var kept = layout.AllSlots.ToHashSet();
            if (OccupiedSlots(layout.Id).Any(slot => !kept.Contains(slot)))
            {
                return ConfigurationChangeResult.SlotsOccupied;
            }

            if (Enumerable.Range(layout.PlatePlaces + 1, Math.Max(0, before.PlatePlaces - layout.PlatePlaces)).Any(place => IsPlaceOccupied(layout.Id, place)))
            {
                return ConfigurationChangeResult.PlacesOccupied;
            }

            if (_catalog.Settings.TryGetValue(layout.Id, out var setting) && setting.Counts.Values.Sum() > layout.SlotsPerStocker.Sum())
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
                if (DeviceRegistrations.Refusal(registered) is { } refusal)
                {
                    return refusal;
                }

                registeredBefore = current;
            }

            try
            {
                _persistence.SaveDevice(layout);
            }
            catch (Exception saveFailure) when (deviceRegistry is not null && registeredBefore is not null)
            {
                // 登録をもとに戻す。戻せなければ、登録だけが変わったまま残る（知らせて、人が設定し直す）
                var undoFailure = await UndoRegistrationAsync(
                    () => deviceRegistry.UpdateAsync(registeredBefore, new HashSet<PanelId> { registeredBefore.TransferPanel }, CancellationToken.None)).ConfigureAwait(false);
                if (undoFailure is null)
                {
                    throw;
                }

                return new DeviceRegistrationLeft(layout.Id, RegistrationDivergence.ChangedWithoutSettings, new AggregateException(saveFailure, undoFailure), ConsumablesChanged: false);
            }

            _catalog.PutDevice(layout);
            if (setting is not null && setting.Places.Keys.Any(place => !layout.HasPlace(place)))
            {
                // 減った置き場所の設定も消す
                var trimmed = setting.WithPlacesUpTo(layout.PlatePlaces);
                _persistence.SaveStockerSetting(layout.Id, trimmed.Counts, trimmed.Priorities, trimmed.Places);
                _catalog.PutSetting(layout.Id, trimmed);
            }

            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>
    /// 装置を消す（使われていないときだけ）。ストッカーの設定と段取り替えのエラーも一緒に消す。
    /// 消耗品の設定を先に消し、そのあと装置の登録（Equipment）から消す（登録から消せなければ、消耗品の設定のない装置として登録に残り、失敗が呼び出した側へ伝わる）。
    /// </summary>
    public Task<ConfigurationChangeResult> DeleteDeviceAsync(DeviceSerialNumber device, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync($"device:{device}", async () =>
        {
            if (!_catalog.Devices.ContainsKey(device))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (IsDeviceInUse(device))
            {
                return ConfigurationChangeResult.InUse;
            }

            // ほかのコンテキスト（ワークの管理など）が使っている装置は、消さない（消耗品の設定も消さない）
            if (deviceRegistry?.Find(device) is RegisteredDevice { Holders.Count: > 0 })
            {
                return ConfigurationChangeResult.InUse;
            }

            _persistence.DeleteDevice(device);
            _catalog.RemoveDevice(device);
            _catalog.RemoveSetting(device);
            _setupErrors.Remove(device);
            if (deviceRegistry is not null
                && await UndoRegistrationAsync(() => deviceRegistry.RemoveAsync(device, cancellationToken)).ConfigureAwait(false) is { } removeFailure)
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
    private static async Task<Exception?> UndoRegistrationAsync(Func<Task<RegistrationResult>> write)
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
        return ChangeConfigurationAsync($"station:{layout.Id}", async () =>
        {
            if (_catalog.Stations.ContainsKey(layout.Id))
            {
                return ConfigurationChangeResult.AlreadyRegistered;
            }

            if (!IsPanelAvailable(layout.TransferPanel, transferPanels))
            {
                return ConfigurationChangeResult.PanelUnavailable;
            }

            if (stationRegistry is not null
                && DeviceRegistrations.Refusal(await stationRegistry.AddAsync(new StationRegistration(layout.Id, layout.TransferPanel), transferPanels, cancellationToken).ConfigureAwait(false)) is { } refusal)
            {
                return refusal;
            }

            try
            {
                _persistence.SaveStation(layout);
            }
            catch (Exception saveFailure) when (stationRegistry is not null)
            {
                var undoFailure = await UndoRegistrationAsync(() => stationRegistry.RemoveAsync(layout.Id, CancellationToken.None)).ConfigureAwait(false);
                if (undoFailure is null)
                {
                    throw;
                }

                return new StationRegistrationLeft(layout.Id, RegistrationDivergence.AddedWithoutSettings, new AggregateException(saveFailure, undoFailure), ConsumablesChanged: false);
            }

            _catalog.PutStation(layout);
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
        return ChangeConfigurationAsync($"station:{layout.Id}", async () =>
        {
            if (!_catalog.Stations.TryGetValue(layout.Id, out var before))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (before == layout)
            {
                return ConfigurationChangeResult.Saved;
            }

            if (before.Kinds.Except(layout.Kinds).Any(kind => IsKindInUseAt(layout.Id, kind)))
            {
                return ConfigurationChangeResult.InUse;
            }

            if (before.TransferPanel != layout.TransferPanel)
            {
                if (IsStationInUse(layout.Id))
                {
                    return ConfigurationChangeResult.InUse;
                }

                if (!IsPanelAvailable(layout.TransferPanel, transferPanels))
                {
                    return ConfigurationChangeResult.PanelUnavailable;
                }
            }

            var registry = before.TransferPanel != layout.TransferPanel ? stationRegistry : null;
            if (registry is not null
                && DeviceRegistrations.Refusal(await registry.UpdateAsync(new StationRegistration(layout.Id, layout.TransferPanel), transferPanels, cancellationToken).ConfigureAwait(false)) is { } refusal)
            {
                return refusal;
            }

            try
            {
                _persistence.SaveStation(layout);
            }
            catch (Exception saveFailure) when (registry is not null)
            {
                var undoFailure = await UndoRegistrationAsync(
                    () => registry.UpdateAsync(new StationRegistration(before.Id, before.TransferPanel), new HashSet<PanelId> { before.TransferPanel }, CancellationToken.None)).ConfigureAwait(false);
                if (undoFailure is null)
                {
                    throw;
                }

                return new StationRegistrationLeft(layout.Id, RegistrationDivergence.ChangedWithoutSettings, new AggregateException(saveFailure, undoFailure), ConsumablesChanged: false);
            }

            _catalog.PutStation(layout);
            return ConfigurationChangeResult.Saved;
        }, cancellationToken);
    }

    /// <summary>
    /// ステーションを消す（使われていないときだけ）。消耗品の設定を先に消し、そのあとステーションの登録（Equipment）から消す
    /// （登録から消せなければ、消耗品の設定のないステーションとして登録に残り、ずれを知らせる）。
    /// </summary>
    public Task<ConfigurationChangeResult> DeleteStationAsync(StationSerialNumber station, CancellationToken cancellationToken) =>
        ChangeConfigurationAsync($"station:{station}", async () =>
        {
            if (!_catalog.Stations.ContainsKey(station))
            {
                return ConfigurationChangeResult.NotFound;
            }

            if (IsStationInUse(station))
            {
                return ConfigurationChangeResult.InUse;
            }

            _persistence.DeleteStation(station);
            _stationPlates.ForgetStation(station);
            _catalog.RemoveStation(station);
            if (stationRegistry is not null
                && await UndoRegistrationAsync(() => stationRegistry.RemoveAsync(station, cancellationToken)).ConfigureAwait(false) is { } removeFailure)
            {
                return new StationRegistrationLeft(station, RegistrationDivergence.RemovedSettingsOnly, removeFailure, ConsumablesChanged: true);
            }

            return ConfigurationChangeResult.Saved;
        }, cancellationToken);

    /// <summary>画面に出す装置の構成（ロックの中で呼ぶ）。</summary>
    private DeviceConfigurationView[] DeviceConfigurations() =>
        _catalog.Devices.Values
            .OrderBy(d => d.Id.Value, StringComparer.Ordinal)
            .Select(d => new DeviceConfigurationView(d.Id, d.TransferPanel, d.SlotsPerStocker.ToArray(), OccupiedSlots(d.Id).Order().ToArray(), IsDeviceInUse(d.Id))
            {
                SlotRanks = d.SlotRanks,
                PlatePlaces = d.PlatePlaces,
                Registration = deviceRegistry?.Find(d.Id) ?? DeviceLookup.Unknown,
            })
            .ToArray();

    /// <summary>画面に出すステーションの構成（ロックの中で呼ぶ）。</summary>
    private StationConfigurationView[] StationConfigurations() =>
        _catalog.Stations.Values
            .OrderBy(s => s.Id.Value, StringComparer.Ordinal)
            .Select(s => new StationConfigurationView(s.Id, s.TransferPanel, IsStationInUse(s.Id)) { Kinds = s.Kinds })
            .ToArray();

    /// <summary>公開中のマップの受け渡しパネルで、ほかの装置もステーションも使っていないか。</summary>
    private bool IsPanelAvailable(PanelId panel, IReadOnlySet<PanelId> transferPanels) =>
        transferPanels.Contains(panel)
        && _catalog.Devices.Values.All(d => d.TransferPanel != panel)
        && _catalog.Stations.Values.All(s => s.TransferPanel != panel);

    /// <summary>
    /// 装置が使われているか：その装置にある消耗品（ストッカー、加工部、受け渡し部、スロットにある所在不明）、
    /// その装置へ届ける予約と指名、許可を出して完了を待っている受け渡しのどれかがある。
    /// </summary>
    private bool IsDeviceInUse(DeviceSerialNumber device)
    {
        ForgetInvalidDesignations();
        return _ledger.Items.Any(c => c.Location switch
            {
                InStocker s => s.Device == device,
                InProcessing p => p.Device == device,
                AtTransferUnit u => u.Device == device,
                LostInSlot u => u.Device == device,
                OnPlate p => p.Device == device,
                _ => false,
            })
            || _platePlaces.HasPlacedAt(device)
            || _plateRequests.All.Any(r => r.Device == device)
            || _ledger.HasDeliveryTo(device)
            || _ledger.HasDesignationTo(device)
            || _pending.Values.Any(p => p.IsAt(device));
    }

    /// <summary>
    /// ステーションが使われているか：そのステーションにある消耗品、許可を出して完了を待っている受け渡し、
    /// AGV が積んでいる消耗品、届ける予約と回収の予約のどれかがある（ステーションは1台だけなので、届ける・回収する搬送はどれもこのステーションにかかわる）。
    /// </summary>
    /// <summary>
    /// その種類の消耗品が、そのステーションにあるか、届ける・返す予定があるか（扱える種類から外せるか）。
    /// 返す先のステーションは、まだ記録していないので、その種類の回収の予約と、AGV に積んだものがあれば予定があるとみなす。
    /// </summary>
    private bool IsKindInUseAt(StationSerialNumber station, ConsumableKind kind) =>
        _ledger.Items.Any(c => c.Kind == kind && (c.Location is AtStation at && at.Station == station || c.Location is OnAgv || _ledger.IsReservedForRecovery(c.Id)))
        || _pending.Values.Any(p => p.IsAt(station));

    private bool IsStationInUse(StationSerialNumber station) =>
        _ledger.Items.Any(c => c.Location is AtStation at && at.Station == station || c.Location is OnAgv)
        || _pending.Values.Any(p => p.IsAt(station))
        || _ledger.HasDeliveries
        || _ledger.HasRecoveries;

    /// <summary>
    /// 装置のふさがっているスロット（減らせない）：消耗品があるスロット（所在不明でスロットがわかっているものを含む）、
    /// 届ける入れ先に決めたスロット、加工中の消耗品の元のスロット。
    /// </summary>
    private IReadOnlySet<SlotRef> OccupiedSlots(DeviceSerialNumber device) => SlotPlanner.Occupied(device, _ledger.Items, _pending.Values);
}
