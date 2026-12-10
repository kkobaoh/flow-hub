using FlowHub.BuildingBlocks.Contracts;
using FlowHub.Equipment;
using FlowHub.Equipment.Contracts;
using FlowHub.Map.Contracts;
using FlowHub.Works;
using FlowHub.Works.Contracts;
using Microsoft.Extensions.Time.Testing;

namespace FlowHub.LayoutSimulator.Tests;

/// <summary>
/// ワークの入庫と指定（ローダーと、人の代わり）の単体のテスト。ワークの記録と設定は、DB に残さない本物（<see cref="InMemoryWorks"/>）を使う。
/// 入庫の間隔は、ばらつきなしの 10分。
/// </summary>
public class WorkDemandTests
{
    private static readonly LoaderSerialNumber Ld1 = new("LD0001");
    private static readonly LoaderSerialNumber Ld2 = new("LD0002");
    private static readonly DeviceSerialNumber Fr1 = new("FR0001");
    private static readonly DateTimeOffset Start = new(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private sealed class NoPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent integrationEvent, CancellationToken cancellationToken)
            where TEvent : IIntegrationEvent => Task.CompletedTask;
    }

    /// <summary>作ったものと、後始末（やり取りが落ち着くのを待つ口）を呼んだ回数。</summary>
    private sealed class Fixture(IWorkLedger ledger, IWorkSettings settings)
    {
        public IWorkLedger Ledger { get; } = ledger;

        public IWorkSettings Settings { get; } = settings;

        public int AfterWorkCalls { get; private set; }

        public WorkDemand Demand(WorkDemandSettings demand) =>
            new(Ledger, Settings, demand, new Random(1), _ =>
            {
                AfterWorkCalls++;
                return Task.CompletedTask;
            }, Start);
    }

    /// <summary>
    /// ローダー LD0001（置ける数は引数）と LD0002（置ける数 1）、装置 FR0001（そのまま → フレーム）、レシピ R1（FR0001 だけ）、サイズ 12インチ。
    /// </summary>
    private static async Task<Fixture> SetupAsync(int capacity = 2)
    {
        var devices = InMemoryEquipment.Create();
        var panels = new HashSet<PanelId> { new("P1"), new("L1"), new("L2") };
        await devices.AddAsync(new DeviceRegistration(Fr1, new PanelId("P1"), new DeviceKind("FR")), panels, Token);
        var settings = InMemoryWorks.Create(devices);
        await settings.AddDeviceSettingAsync(new DeviceWorkSetting(Fr1, WorkForm.Bare, WorkForm.Framed, 1), Token);
        await settings.AddLoaderAsync(new LoaderRegistration(Ld1, new PanelId("L1")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, capacity), panels, Token);
        await settings.AddLoaderAsync(new LoaderRegistration(Ld2, new PanelId("L2")), new LoaderWorkSetting(WorkForm.Bare, WorkForm.Framed, 1), panels, Token);
        await settings.AddRecipeAsync(new Recipe(new RecipeId("R1"), [new RecipeStep([new RecipeStepDevice(Fr1, new DeviceDataName("d"))])]), Token);
        await settings.AddSizeAsync(new WorkSizeId("12インチ"), Token);
        return new Fixture(InMemoryWorks.CreateLedger(settings, new NoPublisher(), new FakeTimeProvider(Start)), settings);
    }

    /// <summary>LD0001 へ、10分ごとに入庫して、レシピ R1・12インチを指定する。</summary>
    private static WorkDemandSettings Every10Minutes(int? priority = null, params string[] loaders) => new()
    {
        Entry = new TimeSpread { Minutes = 10 },
        Loaders = loaders.Length == 0 ? ["LD0001"] : loaders,
        Designations = [new WorkDesignationSetting { Recipe = "R1", Size = "12インチ", Priority = priority }],
    };

    private static DateTimeOffset At(double minutes) => Start.AddMinutes(minutes);

    [Fact]
    public async Task 入庫の間隔がたつまでは入庫しない()
    {
        var f = await SetupAsync();
        var demand = f.Demand(Every10Minutes());

        var changed = await demand.StepAsync(At(10).AddTicks(-1), Token);

        Assert.False(changed);
        Assert.Equal(0, demand.Entered);
        Assert.Empty(f.Ledger.Works());
        Assert.Equal(At(10), demand.NextDue(Start)); // 最初の入庫は、流し始めてから間隔が1回たったとき
    }

    [Fact]
    public async Task 入庫の間隔がたったら通し番号のIDで入庫してすぐ指定し次の入庫の時刻を決める()
    {
        var f = await SetupAsync();
        var demand = f.Demand(Every10Minutes());

        var changed = await demand.StepAsync(At(10), Token);

        Assert.True(changed);
        Assert.Equal(1, demand.Entered);
        var work = Assert.Single(f.Ledger.Works());
        Assert.Equal(new WorkId("W-000001"), work.Id);
        Assert.Equal(Ld1, Assert.IsType<OnLoader>(work.Location).Loader);
        var designated = Assert.IsType<WorkDesignated>(work.Stage);
        Assert.Equal((new RecipeId("R1"), new WorkSizeId("12インチ"), WorkPriority.None), (designated.Recipe.Id, designated.Size, designated.Priority));
        Assert.Equal(2, f.AfterWorkCalls); // 入庫のあとと、指定のあとに、やり取りが落ち着くのを待つ
        Assert.Equal(At(20), demand.NextDue(At(10)));
        Assert.False(await demand.StepAsync(At(10), Token)); // 同じ時刻に、もう一度は入庫しない
    }

    [Fact]
    public async Task 優先度の順位を書いた指定はその順位で指定する()
    {
        var f = await SetupAsync();
        var demand = f.Demand(Every10Minutes(priority: 2));

        await demand.StepAsync(At(10), Token);

        Assert.Equal(WorkPriority.Rank(2), Assert.IsType<WorkDesignated>(Assert.Single(f.Ledger.Works()).Stage).Priority);
    }

    [Fact]
    public async Task 置ける数に空きがなければ空くまで待ち空いたらすぐ入庫して次の間隔はそこから数える()
    {
        var f = await SetupAsync(capacity: 1);
        var demand = f.Demand(Every10Minutes());
        await demand.StepAsync(At(10), Token);

        // 間隔はたったが、ローダーの上にワークが残っている
        Assert.False(await demand.StepAsync(At(20), Token));
        Assert.False(await demand.StepAsync(At(24), Token));
        Assert.Equal(1, demand.Entered);
        Assert.Null(demand.NextDue(At(24))); // 空きを待っているローダーは、次の時刻に数えない

        await f.Ledger.RemoveAsync(new WorkId("W-000001"), Token); // 空いた
        Assert.True(await demand.StepAsync(At(25), Token));

        Assert.Equal(2, demand.Entered);
        Assert.Equal(new WorkId("W-000002"), Assert.Single(f.Ledger.Works()).Id);
        Assert.Equal(At(35), demand.NextDue(At(25)));
    }

    [Fact]
    public async Task 記録にあるIDは飛ばして次の通し番号で入庫する()
    {
        var f = await SetupAsync();
        await f.Ledger.ReportEnteredAsync(Ld2, ReadWorkId.Of(new WorkId("W-000001")), Token);
        await f.Ledger.ReportEnteredAsync(Ld2, ReadWorkId.Of(new WorkId("W-000002")), Token);
        var demand = f.Demand(Every10Minutes());

        await demand.StepAsync(At(10), Token);

        Assert.Equal(1, demand.Entered);
        Assert.Equal(new WorkId("W-000003"), Assert.Single(f.Ledger.Works(), w => w.Location is OnLoader { Loader: var at } && at == Ld1).Id);
        Assert.DoesNotContain(f.Ledger.Works(), w => w.Id.Value.StartsWith("TMP-", StringComparison.Ordinal)); // 同じ ID を出して、仮の ID を付けられることはない
    }

    [Fact]
    public async Task ローダーを書かなければワークの設定のあるローダーすべてにシリアルナンバーの順で入庫する()
    {
        var f = await SetupAsync();
        var demand = f.Demand(Every10Minutes() with { Loaders = null });

        Assert.True(await demand.StepAsync(At(10), Token));

        Assert.Equal(2, demand.Entered);
        Assert.Equal(
            [(new WorkId("W-000001"), Ld1), (new WorkId("W-000002"), Ld2)],
            f.Ledger.Works().OrderBy(w => w.Id.Value, StringComparer.Ordinal).Select(w => (w.Id, ((OnLoader)w.Location).Loader)));
    }

    [Fact]
    public async Task ワークの設定のないローダーを書いたシナリオは作るときに断る()
    {
        var f = await SetupAsync();

        var error = Assert.Throws<ScenarioMismatchException>(() => f.Demand(Every10Minutes(loaders: "LD9999")));

        Assert.Contains("LD9999", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task 指定できなければシナリオの誤りとして知らせる()
    {
        var f = await SetupAsync();
        var demand = f.Demand(Every10Minutes() with { Designations = [new WorkDesignationSetting { Recipe = "NO-SUCH", Size = "12インチ" }] });

        var error = await Assert.ThrowsAsync<ScenarioMismatchException>(() => demand.StepAsync(At(10), Token));

        Assert.Contains("NO-SUCH", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, demand.Entered);
    }
}
