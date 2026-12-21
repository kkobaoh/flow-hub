using FlowHub.Consumables.Application;
using FlowHub.Dispatching.Application;
using FlowHub.Map;
using FlowHub.Map.Contracts;
using FlowHub.Map.Infrastructure;
using FlowHub.Notifications;
using FlowHub.Notifications.Contracts;
using FlowHub.Traffic;
using FlowHub.Traffic.Contracts;
using FlowHub.Traffic.Application;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Logging;

namespace FlowHub.Api.Composition;

/// <summary>マップの下書きを公開した結果。</summary>
internal enum MapPublishResult
{
    /// <summary>公開し、すぐにその版に切り替えた。下書きは消した。</summary>
    Published,

    /// <summary>読んだあとに、ほかの人が下書きを保存したか公開した（公開していない）。</summary>
    Stale,

    NoSavedDraft,

    /// <summary>運転状態がスタート（公開していない）。</summary>
    Running,

    /// <summary>走っている AGV がある（公開していない）。</summary>
    AgvMoving,

    /// <summary>検証で問題が見つかった（公開していない）。装置やステーションの受け渡しパネルがない版も、ここに入る。</summary>
    Invalid,
}

/// <summary>受け渡す相手（装置、ステーション、ローダー）と、その受け渡しパネル。</summary>
/// <param name="Kind">画面に出す、相手の種類の名前。</param>
internal sealed record TransferPartnerPlace(string Kind, string SerialNumber, PanelId Panel);

/// <summary>マップを公開するときの確かめ（副作用のない計算）。</summary>
internal static class MapPublishRules
{
    /// <summary>
    /// 受け渡す相手の受け渡しパネルが、新しい版の受け渡しパネル（特殊消耗品受け渡しパネルを含む）か。そうでない相手ごとに、問題の文を返す。
    /// </summary>
    public static string[] EquipmentProblems(MapSnapshot snapshot, IReadOnlyList<TransferPartnerPlace> partners)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(partners);
        var transfer = snapshot.Panels.Where(p => p.Type is PanelType.Transfer or PanelType.SpecialTransfer).Select(p => p.Id).ToHashSet();
        return [.. partners
            .Where(e => !transfer.Contains(e.Panel))
            .Select(e => $"{e.Kind} {e.SerialNumber} の受け渡しパネル {e.Panel} が、この版にないか、受け渡しパネルではありません。消耗品の構成で受け渡しパネルを変えるか、{e.Kind}を消してください。")];
    }
}

/// <summary>公開した結果と、その中身。</summary>
/// <param name="Version">公開した版の番号（公開したときだけ）。</param>
/// <param name="Problems">検証で見つかった問題（<see cref="MapPublishResult.Invalid"/> のとき）。</param>
/// <param name="Agvs">走っている AGV（<see cref="MapPublishResult.AgvMoving"/> のとき）。ほかは空。</param>
internal sealed record MapPublishOutcome(MapPublishResult Result, int Version, IReadOnlyList<string> Problems, IReadOnlyList<string> Agvs);

/// <summary>
/// マップの下書きを検証し、公開する（組み立て）。マップ、交通整理、配車、消耗品の管理にまたがるので、組み立てで行う。
/// </summary>
/// <remarks>
/// 公開できるのは、運転状態が停止で、走っている AGV がないときだけ。公開したら、すぐにその版に切り替え、下書きを消す。
/// 装置・ステーション・ローダーの受け渡しパネルがない版と、AGV がいまいるパネルがない版は、検証の問題として断る
/// （AGV の現物はそこにいるので、予約を外すと、ほかの AGV が入ってくるおそれがあるため。基本の原則1・2。2026-12-05 に決定）。
/// 公開は1つずつ行い、配車は公開が終わるまで運転開始要求を断る。
/// </remarks>
internal sealed partial class MapPublisher(
    IMapEditor map,
    MapValidationOptions validation,
    TrafficService traffic,
    DispatchingService dispatching,
    ConsumablesService consumables,
    IWorkSettings works,
    ILogger<MapPublisher> logger) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public void Dispose() => _gate.Dispose();

    /// <summary>下書きを、公開するときと同じに検証し、見つかった問題を返す（装置やステーションの受け渡しパネルも確かめる）。</summary>
    public IReadOnlyList<string> Validate(MapDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var result = draft.ToSnapshot(validation);
        return result.IsValid ? [.. EquipmentProblems(result.Snapshot), .. AgvProblems(result.Snapshot)] : [.. result.Errors.Select(e => e.Message)];
    }

    public async Task<MapDraftSave> SaveDraftAsync(int revision, MapDraft draft, DateTimeOffset savedAt, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await map.SaveDraftAsync(revision, draft, savedAt, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>指定された下書きを公開する。内容の指定がなければ共有下書きを使う。</summary>
    /// <param name="revision">読んだときの下書きの番号。</param>
    public async Task<MapPublishOutcome> PublishAsync(int revision, MapDraft? draft, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var shared = await map.ReadDraftAsync(cancellationToken).ConfigureAwait(false);
            if (shared.Revision != revision)
            {
                return Refused(MapPublishResult.Stale);
            }

            draft ??= (shared.Saved as SavedMapDraft)?.Draft;
            if (draft is null) return Refused(MapPublishResult.NoSavedDraft);

            return await dispatching.PublishMapWhileStoppedAsync(
                () => PublishWhileStoppedAsync(draft, cancellationToken), Refused(MapPublishResult.Running), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<MapPublishOutcome> PublishWhileStoppedAsync(MapDraft draft, CancellationToken cancellationToken)
    {
        var moving = traffic.ListAgvs().Where(a => a.State == AgvState.Moving || a.CarrierMoving).Select(a => a.Id.Value).Order(StringComparer.Ordinal).ToArray();
        if (moving.Length > 0)
        {
            return new MapPublishOutcome(MapPublishResult.AgvMoving, 0, [], moving);
        }

        var result = draft.ToSnapshot(validation);
        if (!result.IsValid)
        {
            return new MapPublishOutcome(MapPublishResult.Invalid, 0, [.. result.Errors.Select(e => e.Message)], []);
        }

        var snapshot = result.Snapshot;
        string[] problems = [.. EquipmentProblems(snapshot), .. AgvProblems(snapshot)];
        if (problems.Length > 0)
        {
            return new MapPublishOutcome(MapPublishResult.Invalid, 0, problems, []);
        }

        await map.PublishAsync(snapshot, cancellationToken).ConfigureAwait(false);
        await map.DeleteDraftAsync(CancellationToken.None).ConfigureAwait(false); // 公開したら、下書きは必ず消す
        await traffic.MapPublishedAsync(cancellationToken).ConfigureAwait(false);

        var version = map.CurrentVersion;
        LogPublished(logger, version);
        return new MapPublishOutcome(MapPublishResult.Published, version, [], []);
    }

    /// <summary>AGV がいまいるパネルが、新しい版にあるか（位置がわからない AGV は、確かめない）。</summary>
    private string[] AgvProblems(MapSnapshot snapshot)
    {
        var panels = snapshot.Panels.Select(p => p.Id).ToHashSet();
        return [.. traffic.ListAgvs()
            .Where(a => a.Position is KnownAgvPosition known && !panels.Contains(known.Panel))
            .OrderBy(a => a.Id.Value, StringComparer.Ordinal)
            .Select(a => $"AGV {a.Id} がいるパネル {((KnownAgvPosition)a.Position).Panel} が、この版にありません。先に AGV をこの版にあるパネルへ動かすか、AGV の登録から外してください。")];
    }

    /// <summary>登録してある装置・ステーション・ローダーの受け渡しパネルが、新しい版の受け渡しパネルか（ローダーは 2026-12-09 に足した）。</summary>
    private string[] EquipmentProblems(MapSnapshot snapshot)
    {
        var devices = consumables.Devices.Select(d => new TransferPartnerPlace("装置", d.Value, consumables.DeviceEndpoint(d).Panel));
        var stations = consumables.Stations.Select(s => new TransferPartnerPlace("ステーション", s.Value, consumables.StationEndpoint(s).Panel));
        var loaders = works.Loaders().Select(l => new TransferPartnerPlace("ローダー", l.Registration.SerialNumber.Value, l.Registration.TransferPanel));
        return MapPublishRules.EquipmentProblems(snapshot, [.. devices, .. stations, .. loaders]);
    }

    private static MapPublishOutcome Refused(MapPublishResult result) => new(result, 0, [], []);

    [LoggerMessage(Level = LogLevel.Information, Message = "マップの版{Version}を公開しました。")]
    private static partial void LogPublished(ILogger logger, int version);
}
