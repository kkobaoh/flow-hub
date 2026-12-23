using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works.Application;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.Works.Tests;

/// <summary>ローダー（登録は Equipment、入庫する形・出庫する形・置ける数はワークの管理）のテスト。</summary>
public class LoaderTests
{
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly IReadOnlySet<PanelId> Panels = new HashSet<PanelId> { new("L1"), new("L2"), new("D1") };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static LoaderWorkSetting Setting(WorkForm input = WorkForm.Bare, WorkForm output = WorkForm.Framed, int capacity = 2) => new(input, output, capacity);

    /// <summary>決めた呼び出しから、失敗させる装置の登録（取り消しの失敗を作るため）。</summary>
    private sealed class FailingLoaders(IEquipmentRegistry inner) : IEquipmentRegistry
    {
        public bool FailRemove { get; set; }

        /// <summary>ローダーの受け渡しパネルを、このパネルへ変えようとすると失敗する。</summary>
        public HashSet<PanelId> FailUpdatesTo { get; } = [];

        public IReadOnlyList<DeviceRegistration> ListDevices() => inner.ListDevices();

        public DeviceLookup Find(DeviceSerialNumber device) => inner.Find(device);

        public IReadOnlyList<StationRegistration> ListStations() => inner.ListStations();

        public StationLookup Find(StationSerialNumber station) => inner.Find(station);

        public IReadOnlyList<LoaderRegistration> ListLoaders() => inner.ListLoaders();

        public LoaderLookup Find(LoaderSerialNumber loader) => inner.Find(loader);

        public Task<RegistrationResult> AddAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) => inner.AddAsync(device, availablePanels, cancellationToken);

        public Task<RegistrationResult> UpdateAsync(DeviceRegistration device, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) => inner.UpdateAsync(device, availablePanels, cancellationToken);

        public Task<RegistrationResult> RemoveAsync(DeviceSerialNumber device, CancellationToken cancellationToken) => inner.RemoveAsync(device, cancellationToken);

        public Task<RegistrationResult> HoldAsync(DeviceSerialNumber device, EquipmentHolder holder, CancellationToken cancellationToken) => inner.HoldAsync(device, holder, cancellationToken);

        public Task<RegistrationResult> ReleaseAsync(DeviceSerialNumber device, EquipmentHolder holder, CancellationToken cancellationToken) => inner.ReleaseAsync(device, holder, cancellationToken);

        public Task SetKindGroupsAsync(EquipmentHolder holder, IReadOnlyList<DeviceKindGroup> groups, CancellationToken cancellationToken) => inner.SetKindGroupsAsync(holder, groups, cancellationToken);

        public IReadOnlyList<string> KindConflicts(DeviceSerialNumber device, DeviceKind kind) => inner.KindConflicts(device, kind);

        public Task<RegistrationResult> AddAsync(StationRegistration station, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) => inner.AddAsync(station, availablePanels, cancellationToken);

        public Task<RegistrationResult> UpdateAsync(StationRegistration station, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) => inner.UpdateAsync(station, availablePanels, cancellationToken);

        public Task<RegistrationResult> RemoveAsync(StationSerialNumber station, CancellationToken cancellationToken) => inner.RemoveAsync(station, cancellationToken);

        public Task<RegistrationResult> AddAsync(LoaderRegistration loader, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) => inner.AddAsync(loader, availablePanels, cancellationToken);

        public Task<RegistrationResult> UpdateAsync(LoaderRegistration loader, IReadOnlySet<PanelId> availablePanels, CancellationToken cancellationToken) =>
            FailUpdatesTo.Contains(loader.TransferPanel) ? throw new IOException("登録を変えられません。") : inner.UpdateAsync(loader, availablePanels, cancellationToken);

        public Task<RegistrationResult> RemoveAsync(LoaderSerialNumber loader, CancellationToken cancellationToken) =>
            FailRemove ? throw new IOException("登録から消せません。") : inner.RemoveAsync(loader, cancellationToken);
    }

    [Fact]
    public void 置ける数は1以上で形は決めた値だけ()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LoaderWorkSetting(WorkForm.Bare, WorkForm.Bare, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LoaderWorkSetting((WorkForm)9, WorkForm.Bare, 1));
    }

    [Fact]
    public async Task ローダーを加えると登録と設定の両方に書き変えて消せる()
    {
        var devices = InMemoryEquipment.Create();
        var works = InMemoryWorks.Create(devices);

        Assert.Equal(WorkSettingChangeResult.Saved, await works.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1"), new LoaderKind("LD")), Setting(), Panels, Token));
        Assert.Equal(WorkSettingChangeResult.AlreadyRegistered, await works.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L2"), new LoaderKind("LD")), Setting(), Panels, Token));
        Assert.Equal(new LoaderRegistration(Ld1, new PanelId("L1"), new LoaderKind("LD")), Assert.IsType<RegisteredLoader>(devices.Find(Ld1)).Registration);
        var entry = Assert.Single(works.Loaders());
        Assert.Equal(Setting(), Assert.IsType<LoaderConfigured>(entry.Setting).Setting);

        Assert.Equal(WorkSettingChangeResult.Saved, await works.UpdateLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L2"), new LoaderKind("LD")), Setting(WorkForm.Framed, WorkForm.Framed, 5), Panels, Token));
        Assert.Equal(new LoaderRegistration(Ld1, new PanelId("L2"), new LoaderKind("LD")), Assert.IsType<RegisteredLoader>(devices.Find(Ld1)).Registration);
        Assert.Equal(Setting(WorkForm.Framed, WorkForm.Framed, 5), Assert.IsType<LoaderConfigured>(works.Loaders()[0].Setting).Setting);

        Assert.Equal(WorkSettingChangeResult.Saved, await works.RemoveLoaderAsync(Ld1, Token));
        Assert.Equal(WorkSettingChangeResult.NotFound, await works.RemoveLoaderAsync(Ld1, Token));
        Assert.IsType<UnknownLoader>(devices.Find(Ld1));
        Assert.Empty(works.Loaders());
    }

    [Fact]
    public async Task 種類を入れずに加えるとシリアルナンバーの先頭の2文字になり形が違えば断る()
    {
        var devices = InMemoryEquipment.Create();
        var works = InMemoryWorks.Create(devices);
        var odd = new LoaderSerialNumber("1号口");

        Assert.Equal(WorkSettingChangeResult.Saved, await works.AddLoaderAsync(Ld1, new PanelId("L1"), Setting(), Panels, Token));
        Assert.Equal(WorkSettingChangeResult.KindRequired, await works.AddLoaderAsync(odd, new PanelId("L2"), Setting(), Panels, Token));
        Assert.Equal(new LoaderKind("LD"), Assert.Single(works.Loaders()).Registration.Kind);

        Assert.Equal(WorkSettingChangeResult.Saved, await works.AddLoaderAsync(new LoaderRegistration(odd, new PanelId("L2"), new LoaderKind("搬入口")), Setting(), Panels, Token));
        Assert.Equal(2, works.Loaders().Count);
    }

    [Fact]
    public async Task 種類だけを変えられ種類を入れずに変えると今のままにする()
    {
        var devices = InMemoryEquipment.Create();
        var works = InMemoryWorks.Create(devices);
        await works.AddLoaderAsync(Ld1, new PanelId("L1"), Setting(), Panels, Token);

        Assert.Equal(WorkSettingChangeResult.Saved, await works.UpdateLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1"), new LoaderKind("搬入口")), Setting(), Panels, Token));
        Assert.Equal(new LoaderKind("搬入口"), Assert.IsType<RegisteredLoader>(devices.Find(Ld1)).Registration.Kind);

        Assert.Equal(WorkSettingChangeResult.Saved, await works.UpdateLoaderAsync(Ld1, new PanelId("L2"), Setting(), Panels, Token));
        Assert.Equal(new LoaderRegistration(Ld1, new PanelId("L2"), new LoaderKind("搬入口")), Assert.IsType<RegisteredLoader>(devices.Find(Ld1)).Registration);
    }

    [Fact]
    public async Task 使えないパネルや装置と重なるパネルには加えられない()
    {
        var devices = InMemoryEquipment.Create();
        await devices.AddAsync(new DeviceRegistration(new DeviceSerialNumber("DR0001"), new PanelId("D1"), new DeviceKind("DR")), Panels, Token);
        var works = InMemoryWorks.Create(devices);

        Assert.Equal(WorkSettingChangeResult.PanelUnavailable, await works.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("D1"), new LoaderKind("LD")), Setting(), Panels, Token));
        Assert.Equal(WorkSettingChangeResult.PanelUnavailable, await works.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("X9"), new LoaderKind("LD")), Setting(), Panels, Token));
        Assert.Empty(works.Loaders());
    }

    [Fact]
    public async Task 登録にあって設定のないローダーは設定がないと出し変えると設定できる()
    {
        var devices = InMemoryEquipment.Create();
        await devices.AddAsync(new LoaderRegistration(Ld1, new PanelId("L1"), new LoaderKind("LD")), Panels, Token);
        var works = InMemoryWorks.Create(devices);

        Assert.IsType<LoaderNotConfigured>(Assert.Single(works.Loaders()).Setting);

        Assert.Equal(WorkSettingChangeResult.Saved, await works.UpdateLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1"), new LoaderKind("LD")), Setting(), Panels, Token));
        Assert.IsType<LoaderConfigured>(Assert.Single(works.Loaders()).Setting);
    }

    [Fact]
    public async Task 設定を保存できず登録も取り消せなかったらずれを知らせる()
    {
        var devices = new FailingLoaders(InMemoryEquipment.Create());
        var events = new RecordingPublisher();
        using var works = new WorkSettingsService(new FailingSettingsRepository { FailLoaderSave = true }, devices, events, new FakeTimeProvider());
        devices.FailRemove = true;

        await Assert.ThrowsAsync<AggregateException>(() => works.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1"), new LoaderKind("LD")), Setting(), Panels, Token));

        var diverged = Assert.IsType<LoaderRegistrationDiverged>(Assert.Single(events.Published));
        Assert.Equal((Ld1, LoaderDivergence.AddedWithoutSettings), (diverged.Loader, diverged.Divergence));
        Assert.IsType<LoaderNotConfigured>(Assert.Single(works.Loaders()).Setting);
    }

    [Fact]
    public async Task 変えるとき設定を保存できず登録ももとに戻せなかったらずれを知らせる()
    {
        var devices = new FailingLoaders(InMemoryEquipment.Create());
        await devices.AddAsync(new LoaderRegistration(Ld1, new PanelId("L1"), new LoaderKind("LD")), Panels, Token);
        var events = new RecordingPublisher();
        using var works = new WorkSettingsService(new FailingSettingsRepository { FailLoaderSave = true }, devices, events, new FakeTimeProvider());
        devices.FailUpdatesTo.Add(new PanelId("L1")); // もとのパネルへ戻せない

        await Assert.ThrowsAsync<AggregateException>(() => works.UpdateLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L2"), new LoaderKind("LD")), Setting(), Panels, Token));

        var diverged = Assert.IsType<LoaderRegistrationDiverged>(Assert.Single(events.Published));
        Assert.Equal((Ld1, LoaderDivergence.ChangedWithoutSettings), (diverged.Loader, diverged.Divergence));
        var entry = Assert.Single(works.Loaders());
        Assert.Equal(new PanelId("L2"), entry.Registration.TransferPanel); // 登録だけが変わったまま残る
        Assert.IsType<LoaderNotConfigured>(entry.Setting);
    }

    [Fact]
    public async Task 消すとき設定は消えたが登録から消せなかったらずれを知らせる()
    {
        var devices = new FailingLoaders(InMemoryEquipment.Create());
        var events = new RecordingPublisher();
        using var works = new WorkSettingsService(new FailingSettingsRepository(), devices, events, new FakeTimeProvider());
        Assert.Equal(WorkSettingChangeResult.Saved, await works.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1"), new LoaderKind("LD")), Setting(), Panels, Token));
        devices.FailRemove = true;

        await Assert.ThrowsAsync<IOException>(() => works.RemoveLoaderAsync(Ld1, Token));

        var diverged = Assert.IsType<LoaderRegistrationDiverged>(Assert.Single(events.Published));
        Assert.Equal((Ld1, LoaderDivergence.RemovedSettingsOnly), (diverged.Loader, diverged.Divergence));
        Assert.IsType<LoaderNotConfigured>(Assert.Single(works.Loaders()).Setting); // 設定のないローダーとして、登録に残る
    }
}
