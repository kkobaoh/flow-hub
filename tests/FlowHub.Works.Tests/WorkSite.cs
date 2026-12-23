using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using FlowHub.Works.Domain;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Works.Tests;

/// <summary>
/// テストの「現場」を組む小道具：装置の登録（Equipment）と、ワークの設定（DB に残さない）。
/// 装置は、渡した順に受け渡しパネル P1、P2、… に置き、装置の種類はシリアルナンバーの頭の2文字にする（FR0001 なら FR）。
/// </summary>
internal sealed record WorkSite(IEquipmentRegistry Devices, IWorkSettings Settings, IReadOnlySet<PanelId> Panels)
{
    public static readonly LoaderSerialNumber Ld1 = new("LD0001");
    public static readonly DeviceSerialNumber Fr1 = new("FR0001"); // そのまま → フレーム
    public static readonly DeviceSerialNumber Dc1 = new("DC0001"); // フレーム → フレーム

    /// <summary>ローダーを置く受け渡しパネル。</summary>
    private static readonly PanelId LoaderPanel = new("L1");

    /// <summary>装置を登録し、渡したワークの設定を決めた現場（ローダーとレシピは、まだない）。</summary>
    /// <param name="devices">登録する装置（ワークの設定を渡さなかった装置は、ワークを扱わない装置）。</param>
    public static async Task<WorkSite> CreateAsync(IReadOnlyList<DeviceSerialNumber> devices, IReadOnlyList<DeviceWorkSetting> settings, CancellationToken cancellationToken)
    {
        var registry = InMemoryEquipment.Create();
        var panels = new HashSet<PanelId>(devices.Select((_, i) => new PanelId($"P{i + 1}"))) { LoaderPanel };
        for (var i = 0; i < devices.Count; i++)
        {
            await registry.AddAsync(new DeviceRegistration(devices[i], new PanelId($"P{i + 1}"), new DeviceKind(devices[i].Value[..2])), panels, cancellationToken);
        }

        var works = InMemoryWorks.Create(registry, new IgnoringPublisher(), new FakeTimeProvider());
        foreach (var setting in settings)
        {
            await works.AddDeviceSettingAsync(setting, cancellationToken);
        }

        return new WorkSite(registry, works, panels);
    }

    /// <summary>
    /// いつもの現場：装置 FR0001（そのまま → フレーム）と DC0001（フレーム → フレーム。どちらも持てる数 1）、
    /// ローダー LD0001（受け渡しパネル L1。そのままで入庫、フレームで出庫、置ける数 2）。
    /// </summary>
    /// <param name="devicesNotHandlingWorks">登録だけする、ワークを扱わない装置。</param>
    public static async Task<WorkSite> StandardAsync(CancellationToken cancellationToken, params DeviceSerialNumber[] devicesNotHandlingWorks)
    {
        var site = await CreateAsync(
            [Fr1, Dc1, .. devicesNotHandlingWorks],
            [new DeviceWorkSetting(Fr1, WorkForm.Bare, WorkForm.Framed, 1), new DeviceWorkSetting(Dc1, WorkForm.Framed, WorkForm.Framed, 1)],
            cancellationToken);
        await site.Settings.AddLoaderAsync(new LoaderRegistration(Ld1, LoaderPanel, new LoaderKind("LD")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 2), site.Panels, cancellationToken);
        return site;
    }

    /// <summary>その装置1台だけの工程（デバイスデータの名前は d）。</summary>
    public static RecipeStep Step(DeviceSerialNumber device) => new([new RecipeStepDevice(device, new DeviceDataName("d"))]);

    /// <summary>レシピ R1（FR0001 → DC0001）。</summary>
    public static Recipe R1 { get; } = new(new RecipeId("R1"), [Step(Fr1), Step(Dc1)]);

    /// <summary>レシピ R1 を指定して、その数だけ工程を終えたワークの進み具合（サイズは 12インチ、優先度は順位なし）。</summary>
    public static WorkDesignated Stage(int completedSteps) => new(R1, new WorkSizeId("12インチ"), WorkPriority.None, completedSteps);

    /// <summary>もう記録のあるワークを置いて、ワークの記録を開く（保存先は、保存したものを覚える）。</summary>
    public async Task<(WorkLedger Ledger, RememberingRepository Repository)> OpenLedgerAsync(
        IReadOnlyList<WorkRecord> works, IEventPublisher publisher, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        var repository = new RememberingRepository(new WorkLedgerSnapshot(works, 0));
        var ledger = new WorkLedger(repository, Settings, publisher, timeProvider);
        await ledger.LoadAsync(cancellationToken);
        return (ledger, repository);
    }
}
